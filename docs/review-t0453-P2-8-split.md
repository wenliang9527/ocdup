# 检单：t-0453 / P2-8 长方法拆分复核

- **单号**：t-0453（v0.4.53 预备批，未提交工作树）
- **检级**：`[复核:L1]` —— **省审（同源、非独立）**，本席 = 池参议（项目层），不构成跨源 L1 独立复核
- **检员**：dsh-d0ed / 池参议 / session-ef73f3df-289f-47bc-86b2-42d7f59799e8
- **派单方**：zc-6942（池中书）
- **检期**：2026-12-07
- **裁决**：**verdict = revise**（1 项 P1 必须修，2 项 P3 建议随修）

---

## 一、检了什么（检单第一栏）

| 项 | 内容 |
|---|---|
| 改动面 | 4 文件 / +273 −131：`RttCli.cs`(172)、`WatchCli.cs`(172)、`WatchCliTests.cs`(+58)、`Ocdup.csproj`(版本 0.4.52→0.4.53) |
| 对照基线 | `git show HEAD:` 各文件原文 vs 当前工作树（逐行机械比对，非只看 diff 摘要） |
| 验收口径 | 派单方 acceptance 三条 |
| 门禁复跑 | build / 单测 / e2e / 描述预算（实测值见第三节） |
| 行为对照 | HEAD(v0.4.52,mvid 4998ada3) 独立 worktree 构建 vs 工作树(v0.4.53,mvid 708d90a6)，同夹具双跑比对输出 |

## 二、怎么检的（检单第二栏）

1. **逐行机械比对**：以 `git show HEAD:<file>` 取原文，与工作树当前内容按阶段语义逐块对齐（RttCli 六阶段、WatchCli 四段），不是只看 `git diff` 的增删行——diff 会把「搬移」显示成删+增，语义漂移恰躲在搬移里。
2. **独立 worktree 双构建**：`git worktree add D:\tmp\ocdup-verify-t0453 HEAD` 构建旧版，与工作树新版并存，同一假后端夹具跑同一命令，比对 stdout/stderr/退出码。
3. **门禁实跑**：build（warnaserror 已由 `Directory.Build.props` 全局开启）、`dotnet test`、`python tools/e2e_fake_backend.py`（含 Traceback 检查）、`python tools/measure_tools.py --budget 25500`。
4. **静态核查**：未用参数 / 死代码 / 注释漂移 / 异常路径资源释放 / ConfigureAwait 一致性。

---

## 三、门禁实测（全绿，与派单方申报一致）

| 门禁 | 申报 | 实测 | 判 |
|---|---|---|---|
| build（warnaserror） | 0 警告 | **0 警告 0 错误** | ✅ |
| 单测 | 510（507+3） | **510 通过 / 0 失败 / 2s** | ✅ |
| e2e | 55 段 exit 0 | **55 段 exit 0，Traceback 零命中** | ✅ |
| 描述预算 | 15,799 ≤ 25,500 | **15,799 通过** | ✅ |
| 版本 | 0.4.53 | `ocdup 0.4.53 (mvid 708d90a6)` | ✅ |

> 注：本席未复跑 DSH 面板四套件（派单方申报 ALL PASS，且本批零面板改动），依「已通过的检查不重跑」纪律从简。

---

## 四、发现项

### 🔴 P1-1（必修）WatchCli Ctrl+C 路径 `done: N sample(s)` 计数恒为 0 —— 语义漂移

**派单方 acceptance 原文要求**：「纯机械抽取零语义漂移」。此条**不成立**。

**根因**：拆分后 `samples` 从 `RunAsync` 的局部变量变成了 `SampleLoopAsync` 的局部变量。Ctrl+C 时 `WaitForNextTickAsync` 抛 `OperationCanceledException`，该异常**从 `SampleLoopAsync` 内部穿出**，导致元组赋值这一句从未完成：

```csharp
var (samples, backendLost) = (0, false);
try
{
    (samples, backendLost) = await SampleLoopAsync(...);   // ← OCE 时这一句整体不执行
}
catch (OperationCanceledException) { /* Ctrl+C 收尾 */ }

notes.WriteLine($"done: {samples} sample(s).");   // ← samples 恒为初始值 0
```

拆分前 `samples` 与 Catch 同处一个方法作用域，catch 之后读到的是**已累计的真实值**。

**实测证据**（同夹具、同参数、同假后端，100ms 间隔跑 2.5s 后发 Ctrl+Break）：

| 版本 | stdout 采样行 | done 行 |
|---|---|---|
| HEAD v0.4.52 (mvid 4998ada3) | 23 | `done: 23 sample(s).` |
| 工作树 v0.4.53 (mvid 708d90a6) | 23 | `done: 0 sample(s).` ← **错误** |

**正常路径不受影响**（`--count 3` 走 `return (samples,false)`，元组赋值成功）：

| 版本 | `--count 3` 结果 |
|---|---|
| HEAD v0.4.52 | exit 0，`done: 3 sample(s).` |
| 工作树 v0.4.53 | exit 0，`done: 3 sample(s).` |

**影响面**：仅 Ctrl+C 收尾路径；退出码仍为 0（正确），仅统计行数字错。但 Ctrl+C 是 `watch` **最常用的退出手法**（无 `--count` 时的唯一正常出口），因此这是用户每次正常使用都会看到的错误输出。

**为什么 e2e 拦不住**：e2e 只用 `--count 3` 断言 CSV 行数（`tools/e2e_fake_backend.py:877-881`），不覆盖 Ctrl+C 收尾路径——与本批新增的 3 件单测同理，都打在纯函数面 `ResolveWatchableSymbols` 上。这是**拆分引入的、自动化盲区内的回归**。

**修复建议**（任选，均小改）：
- **甲案（推荐，最贴近原语义）**：`SampleLoopAsync` 不再靠返回值传 samples，改为把 `samples`/`failures` 提升为可观察状态——例如传入 `Action<int> onSample` 或在 catch 里返回 `(samples, false)` 而非让 OCE 穿出。最小形态：
  ```csharp
  catch (OperationCanceledException) { return (samples, false); }  // 在 SampleLoopAsync 内吞 OCE
  ```
  然后 `RunAsync` 的 catch 只剩 halt 提示逻辑（halt 提示需要知道"是否被取消"，可让返回值加一个 `Cancelled` 标志）。
- **乙案**：`RunAsync` 在 catch 里用一个 ref 持有者（如 `int[] samplesBox` / 小类）接收累计值。丑，不推荐。
- **丙案**：`SampleLoopAsync` 返回 `(Samples, BackendLost, Cancelled)`，OCE 在内部捕获并置 `Cancelled=true`，`RunAsync` 依 `Cancelled` 决定是否打 halt 提示。语义最清晰。

**必须同时补钉子**：本批新增 3 件单测都只测纯函数面，**Ctrl+C 收尾这条回归路径零覆盖**。建议补一件行为测试（可用可注入的 `CancellationTokenSource` + 立即取消，断言返回的 samples 与打出的 done 行一致），否则同类漂移下次仍会漏。

---

### 🟡 P3-1（建议随修）`ConnectDataPortAsync` 异常路径不再释放 TcpClient

拆分前 `using var tcp = new TcpClient();` 在 `RunCoreAsync` 作用域内，连接失败（重试预算耗尽、抛非可重试异常）时由 `using` 在栈展开中释放。

拆分后 `TcpClient` 在 `ConnectDataPortAsync` 内部 `new`，该方法**没有 try/finally**：

```csharp
private static async Task<TcpClient> ConnectDataPortAsync(RttOptions options, CancellationToken ct)
{
    var tcp = new TcpClient();          // ← 抛异常时无人 Dispose
    ...
    await tcp.ConnectAsync(...);
    ...
}
```

调用方 `using var tcp = await ConnectDataPortAsync(...)` 只在**成功返回后**才接管所有权；抛出时那个实例已泄漏。

**实际影响极小**：该异常会穿到 `RunAsync` 的 `SocketException`/`IOException` catch，随即进程退出，句柄由进程回收。但这是「零语义漂移」字面要求下的一处真实差异，且未来若 `ConnectDataPortAsync` 被复用（如加重试外层），泄漏会变成真问题。

**建议**：`catch` 分支外补 `try { ... } catch { tcp.Dispose(); throw; }`，或在方法内 `try/finally` + 成功时置标志不释放。

---

### 🟡 P3-2（建议随修）注释与实现的一处不一致

`WatchCli.cs:82-83` 的注释仍写「`--halt` 时收尾 resume 已在 **`SampleCoreAsync`** 的 finally 里发出」——该注释原本就在，指向的是 `SampleCoreAsync`（采样一拍的方法），拆分后 halting 语义确实仍在 `SampleCoreAsync`，注释本身没错。但 `SampleLoopAsync` 的 XML 注释称「Ctrl+C 以 OCE 原样上抛给调用方」，与 P1-1 的缺陷互为印证——设计意图明确，**实现却没把 samples 带出去**。修 P1-1 时请同步校准这两处注释。

---

## 五、无问题确认项（逐条对照 acceptance）

| acceptance 要求 | 结论 |
|---|---|
| RttCli 控制块扫描三出口等价 | ✅ NotFound→(null,false)→Runtime(1)；Ctrl+C→(null,false)→Runtime(1)；超时→(null,true) 带 stderr 提示继续开流。三出口与拆分前一致 |
| external listener 跳过扫描 | ✅ `if (!CapturesProcessOutput) return (null, true)` 与原 `if (CapturesProcessOutput) { ...scan... }` 等价 |
| `--info` 时机与退出码 | ✅ scan 之后、server start 之前，返回 `ExitCode(None)=0`，与原一致 |
| RttCli 退出码家族 0/1/2/3 | ✅ `ExitCode()` 映射未动；setup 拒/server 拒→1，用法→2，Backend→3，Data→1（catch 四形全保留） |
| RttCli stderr/stdout 分流 | ✅ 逐字比对：setup 拒、控制块未找到、扫描超时、server 拒、开流提示、--seconds/限额/对端断开/ done 共 8 处文案与流向全一致 |
| RttCli finally 清理（rtt server stop / rtt stop） | ✅ 仍在 `RunAsync` 的 finally，`CancellationToken.None` 未动 |
| WatchCli 30 连败 backendLost=true 不打 done 行 | ✅ `if (backendLost) return ExitBackend;` 在实际 `return` 之上，与拆分前 `return ExitBackend` 等价 |
| WatchCli Ctrl+C 时 halt 提示留在调用方 catch | ✅ 位置正确——但 P1-1 的 samples 未随之传出 |
| WatchCli stderr/stdout 分流（csv→stderr） | ✅ `notes` 仍由 `NotesToStderr` 决定，banner/收尾/CSV 表头位置全一致 |
| 无未用参数 / 死代码 | ✅ `pad` 移入 `WriteBanner` 后仍被使用；`notes` 参数按派单方说明「经核实循环体内未用故不传」——复核确认：`SampleLoopAsync` 体内只有 `Console.Error` 与 `Console.WriteLine`，确无 notes 使用 |
| 新增 3 件单测夹具正确 | ✅ 三件夹具逐条核对：精确命中+超限警告（`gBig` 8 字节→警告含地址 0x20000010）；重名跳过（2 地址）；`Take(3)` 封顶（4 个 gcount 大小写变体只报前 3）。**派单方自述的首版夹具错误（把 gCounter 当 gcount 变体）确已自纠**——现夹具 4 个变体长度均为 6，与 `gcount` 同长，大小写不敏感匹配成立 |
| csproj 版本 0.4.52→0.4.53 | ✅ 且 `--version` 实跑确为 0.4.53 |

---

## 六、工作树附带观察（**非本批改动，提请派单方注意**）

提交前 `git status` 会看到本批 4 文件之外还有两项未跟踪内容，`git add -A` **会把它们一并提交**：

| 项 | 体量 | 说明 |
|---|---|---|
| `%SystemDrive%/` | 3 文件 **964.6 KB** | Windows 图标缓存 DB（`cversions.2.db` 等），由 shell/环境枚举生成于本仓 CWD（创建时间 2026-12-07 15:28） |
| `.agent-bus/` | 5 文件 7.8 KB | 协作总线在本仓落的事件/状态文件 |

**根因链**：v0.4.51 按审计 P2-19「清历史会话残留」从 `.gitignore` **删掉了 `%SystemDrive%/` 与 `undefined/` 两条防御规则**，但**产生这类目录的机制仍在**——本次实测目录在规则删除后重新出现，且不再被忽略。

**建议**：本批提交时**显式点名 4 个文件**（`git add <file>...`，勿用 `-A`/`. `），并把 `%SystemDrive%/`、`.agent-bus/` 两条规则补回 `.gitignore`（可记为 v0.4.51 P2-19 的收尾勘误：删防御规则的同时应确证产生机制已消失）。

---

## 七、裁决

**verdict = revise**

- **必改**：P1-1（Ctrl+C `done` 计数恒 0）+ **补一件 Ctrl+C 收尾行为测试**封住盲区。
- **建议随修**：P3-1（`ConnectDataPortAsync` 异常路径泄漏 TcpClient）、P3-2（修 P1-1 时同步校准注释）。
- **提交纪律**：按第六节显式点名文件，勿 `git add -A`。

修毕请重跑五门禁（build / 510+1 单测 / e2e 55 段 / 预算 / 面板），并可复跑本检单第四节的 Ctrl+C 双版本对照脚本作为针对性回验。

> **同源、非独立**：本检由池参议（与执笔方同处 Ocdup 项目层）执行，属章程 §85 项目层「省审」，不构成跨源 L1 独立复核。若需独立视角，须转左相（bus-dsh）。
