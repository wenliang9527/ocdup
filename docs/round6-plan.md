# ocdup 第六轮优化方案(2026-12-07)

依据:2026-12-07 全项目审查(34 个源文件通读 + 新手路径模拟 + doctor 一手实测),关键论断
逐条人工复核落到了具体代码上(含一处审查初稿的影响面修正——P2 定向失效不是"无害死分支",
而是把 v0.4.31 要防的竞态原样放回主失败路径)。

当前基线(v0.4.41 + 工作区两处已修待提交):build 0 警告、单测 469(+54 相关过滤绿)、
e2e 55 段、面板四套件 250、预算 25,307 ≤ 25,500。

关联:`docs/serve-mode-design.md`(v0.5.0 HTTP 常驻;**本地 WIP 设计稿,尚未入库**——fresh clone
无此文件属正常,是否收编由作者定)的 D2 OpGate 设计依赖 BackendSession
层稳定——**批 A 是 serve 动工的前置**,P1 级闸泄漏在多会话 daemon 下等于全后端挂死。

---

## 批次 A:v0.4.42 —— 并发收口(serve 前置,直接执行)

> **执行记录(2026-12-07)**:已全部落地并过五门禁(build 0 警告 / `--version` 0.4.42 /
> 单测 **473**(+4 ChannelGateDisciplineTests)/ e2e 55 段 exit 0 / 面板四套件 ALL PASS /
> 预算 25,307 ≤ 25,500)。A1 按"陷阱"预案拆 `AcquireCoreAsync` 无闸内核(改 internal 供
> 单测经假服务端附真实连接);A2 实际拆法比预案更进一步——探测体参数化为
> `ProbeHeldGateAsync(TclRpcClient?)`,null 窗口可直接注入,无需竞态运气;测试接缝三件
> (CreateForTests / ChannelGateCountForTests / RewindChannelActivityForTests)。

### A0 提交已修两处(2026-12-07 已改在工作区)

| 项 | 内容 | 证据/位置 | 状态 |
| --- | --- | --- | --- |
| P1 | 心跳闸许可泄漏:ProbeIdleAsync 拿 `_channelGate` 后 `if (client is null) return;` 位于 try 之外,并发作废命中即永久泄漏许可 → 全后端挂死且静默(外层 catch{} 吞掉) | `BackendSession.cs` ProbeIdleAsync(修前 426–428) | 已修:判空移进 try,`client` 提为可空局部;build 0W + 54 相关单测绿 |
| P2 | "定向失效"死分支:`ExecuteAsync` catch 里 `used.Client is not null` 恒假(used 只在成功返回后赋值),`else Invalidate()` 把"失败与清理之间"并发新连接一起杀掉——正是 v0.4.31 要防的竞态 | `BackendSession.cs:103/133`(修前行号) | 已删:失效统一由 ExecuteOnceAsync 的 catch 负责(其 catch 对所有穿出异常先作废再 throw,不变量成立),注释交代归属 |

### A1 RestartAsync 补 `_connectGate`

- **现状**:`RestartAsync`(BackendSession.cs:275)不持闸就 `Invalidate()` + `_launcher.Stop()` +
  linger 循环,与 `StopAsync`(314 行持闸,注释立规矩"断开不能和一次正在进行的 Acquire 交叉")
  不一致。set_target 与任意硬件工具并发时:可能杀掉别处刚拉起的 openocd;并发工具还会在
  restart 的 stop 与 start 之间**用旧 cfg 拉起新后端**。
- **⚠️ 陷阱**:不能直接把方法体包进 `WaitAsync/Release`——286 行调的 `AcquireAsync` 自己要拿
  同一把闸(SemaphoreSlim 不可重入),立即自死锁。
- **改法**:`AcquireAsync` 拆两层——闸壳(现有调用方不动)+ `AcquireCoreAsync`(无闸内核,现
  try 体原样搬入);`RestartAsync` 全程持闸调 `AcquireCoreAsync`,stop→start 原子。
- **验证**:TargetToolsTests(set_target 语义不变);新增"Restart 期间并发 ExecuteAsync 排队
  而非交错"单测(经 A2 的 CurrentCount 钩子观察闸占用)。
- **风险**:持闸范围变大(linger 最长 2s + 启动超时内其他工具排队)——这正是单探针的正确语义,
  与 serve OpGate 的"排队等待 + ct 可取消"同款。

### A2 回归钩子:钉死"拿闸→提前 return 必还闸"

- 抽 `internal Task ProbeIdleOnceAsync()`(方法体移入;Timer 外壳保留 try/catch 吞异常语义),
  加 `internal int ChannelGateCountForTests => _channelGate.CurrentCount;`(InternalsVisibleTo 已配)。
- 回归测试(BackendSessionTests):①client=null 路径调用前后 CurrentCount 相等(client=null
  在 traffic 记录前返回,无需后端与配置);②探测成功/失败两形态闸归位。
- 顺手复查:全仓 `WaitAsync` 后提前 return 的形状——其余三处(ExecuteAsync/Restart 的
  AcquireAsync/StopAsync)均"拿闸即进 try",ProbeIdleAsync 是孤立笔误,收敛后此形状成纪律。

## 批次 B:工具层样板收敛(契约不变)

> **执行记录(2026-12-07)**:落地 **B2/B3/B4/B5/B6/B7/B8/B9 八项**,**B1 勘误撤回**——
> 落地时逐点核实发现审计前提有误:15 处 catch 里 9 处"纯 return Message"的 try 体并非纯直通,
> 而是把 ExecuteAsync 输出组装进带头报告(`halt issued...`/`flash banks:...`/`ran:...`);
> 扁平化 ExecuteSafeAsync 会把失败路径输出从裸 `ERROR:` 变成「成功头+错误体」,halt 失败还会
> 带出误导性的「read/write now works reliably」next 行——是契约变更而非零风险收敛,已回滚。
> ExecuteSafeAsync 不引入;catch 样板的根治属长时期的结构题(工具层返回类型化结果,挂 D3)。
> 其余八项全过五门禁(单测 475 / e2e 55 段全绿=文案契约零漂移的直接证据 / 预算 25,307 不变;
> 净行数 +199/−193≈持平——B 的收益在**单一真源**(改文案一处生效、新工具不漏抄样板),
> 不在行数;原「净删 150-250 行」估算随 B1 撤回作废)。版本 v0.4.44(批 E 因含代码变更
> 先占了 v0.4.43)。

| # | 项 | 证据/位置 | 改法 |
| --- | --- | --- | --- |
| B1 | 15 处 `catch (BackendException) return Message` | FlashTools.cs:32/513、MemoryTools.cs:115/197/300、SymbolTools.cs:95/185、SvdTools.cs:137/199、BpTools.cs:216、ExecTools.cs:42/109/140、BackendTools.cs:45/119/232 | `BackendSession.ExecuteSafeAsync(...)` 包 ExecuteAsync;形状有出入的个别点保留并注明。ExecTools 的三处 try/catch 直接消失,不再单列本地 RunAsync |
| B2 | 3 处进度泵样板 | FlashTools.cs:96–110/504–521、MemoryTools.cs:293–308 | `FlashProgress.RunWithPumpAsync<T>(session, server, meta, Func<Task<T>> work)`;"先停泵再收尾"语义原样 |
| B3 | SvdTools 2×20 行寄存器解析前导 | SvdTools.cs:108–128 vs 164–183 | 抽 `ResolveRegister(cfg, name)`,建议文案只维护一份 |
| B4 | 10 处 hex 错误文案逐字重复 | MemoryTools.cs:35/143/264、BpTools.cs:63/90/127/165、ExecTools.cs:99、FlashTools.cs:171/360、IdentifyTools.cs:35 | `Parsing.HexAddressError(name, value)`;文案逐字不变 |
| B5 | LooksLikeFailure/LooksLikeError 同实现 | FlashTools.cs:556、MemoryTools.cs:347 | 合一 `Parsing.IsFailureOutput` |
| B6 | read_memory JSON 双段构造 | MemoryTools.cs:75–89 vs 98–110 | 参数化构造(唯一差异 fallback 字段);v0.4.39 e2e 钉死形态不得漂移 |
| B7 | read_only BLOCKED 指引 3 处手写 | PermissionGate.cs:15–16(正源)、BackendTools.cs:73–75、TargetTools.cs:39–41 | `PermissionGate.ReadOnlyHint` 常量,后两处改引用 |
| B8 | 5 处 Endpoint 手写插值 | BackendSession.cs:199/204/212/236/327 | 改调已有 `Endpoint(cfg)` |
| B9 | CLI RunAsync 四胞胎前导 | WatchCli.cs:24–35、RttCli.cs:32–43、BurnCli.cs:21–32、VerifyCli.cs:18–29 | 抽 Cli 层公共入口(Help→Errors→usage→return 2) |

## 批次 C:正确性小项

> **执行记录(2026-12-07)**:落地 **C1/C2/C3/C4/C5/C6/C8/C9/C12/C13 十项**(C7/C11 按下方
> "明确不做"暂缓),版本 v0.4.45。三处勘误/决策:① **C1 真实路径与审计描述不同**——溢出不在
> "配置 >2³¹"(总闸 CheckReadLimit 用 long 比较本就安全),而在 count×width 巨大 + 上限宽松时
> 字节降级路径的 `(int)totalBytes` 截断为负;修=双保险(ReadMemory 前置 >int.MaxValue 拒绝+
> 配置层 memory_read_max_bytes 上限 int.MaxValue,TakeLong 加 max 参数);② **C4 无现状 bug**——
> 白名单 10 键当前全被 ApplyFrom 接住,风险是将来加键忘接的漂移口;修=**行为级防漂移测试**
> (每个白名单键打可观测补丁值+白名单集与用例集互锁断言),比静态清单更强,未改 ApplyFrom;
> ③ **C9 勘误**——单字 `Extract(uint,...)` 并非死代码,`long[]` 重载的 1 字快速路径就在调它
> (审计"生产已不走"有误),只修正注释不再迁测试。C3 行为变严已实测(拼错命令 exit 2 带指引,
> 无参数=stdio 不变)。单测 475→**479**(+C1 配置上限+C4 防漂移+C5 别名×2)。

| # | 项 | 证据/位置 | 改法 |
| --- | --- | --- | --- |
| C1 | memory_read_max_bytes 溢出隐患 | MemoryTools.cs:63(`(int)totalBytes`) | OcdConfig 解析层拒绝 > int.MaxValue + 指引 dump_memory;越界单测 |
| C2 | dump SHA256/预览同步 IO 占死线程池 | MemoryTools.cs:319–337 | 异步流 + ComputeHashAsync;e2e dump OK/PARTIAL 段回归 |
| C3 | 未知子命令静默落 stdio 挂起 | Program.cs:29–64 | 未知名 → stderr 报错 + exit 2;"无参数=stdio"不变;版本史记录行为变严 |
| C4 | set_permissions 静默失效口 | OcdConfig.cs:254–283(ApplyFrom 对白名单内无 Take* 的键静默忽略) | ApplyFrom 对未处理键报错;与 D2 联动防漂移测试(白名单集==处理集) |
| C5 | WithRuntimeChanges 共享引用别名陷阱 | OcdConfig.cs:218–235(集合浅拷) | 四个集合字段克隆;"改克隆体不动原实例"单测 |
| C6 | ProbePortAsync 吞取消 | OpenOcdLauncher.cs:39–53(`catch { return false; }`) | catch 谓词排除 OperationCanceledException;连带恢复 Restart/Stop linger 取消语义(StopAsync 不再假报 backend stopped) |
| C8 | ELF 缓存淘汰任意条目(注释称"最旧先走") | SymbolTools.cs:294–295 | 按 mtime 最旧删除;注释一致化 |
| C9 | watch 单字 Extract 重载生产已不走 | WatchCli.cs:346–351(注释自述保留给测试) | 迁测试文件或改用 long[] 重载;v0.4.40 双字 e2e 断言不动 |
| C12 | RttCli 重试只捕 SocketException | RttCli.cs:184–195 | 加 IOException / ObjectDisposedException |
| C13 | DoctorCli 不可取消 | DoctorCli.cs:149 | ExecuteAsync 透传 ct |

## 批 T:真机验证(2026-12-07 执行,AT32F403AVGT7 灌装工装板 + 有线 CMSIS-DAP/DAPLink + atopenocd-py32)

> **执行记录**:三轮只读链(doctor → connect → flash_info → read_memory text/json → verify×3 →
> list/read_variable → halt/resume → 降级探针 ×5 → disconnect)经 MCP stdio 驱动脚本跑通,
> 产物三件:① **A-9 定案**——halt 态裸 `reg pc` = `pc (/32): 0x08005896`(冒号+(/32) 结构同
> 注释,值 8 位 hex;此前记载的 10 位 `0x080002ab62` 未再现),解析代码无需动,注释已修正;
> 附带实测 running 态 fork 报 "Could not read register"(ocd.json reg 只在 halt 后的
> CoreRegsReportAsync 路径使用,不受影响);② **F-2 定案**——fork 的 `flash info` 不打逐扇区行,
> 只有摘要行 `sector num: 0x100`,CountSectors 原实现解析不到 → 真机产物 = CountSectors 加
> 摘要行 fallback(hex/decimal 都认,# 行优先;+3 单测,真机原文逐字入测)→ **fork 上 erase 的
> 默认 last=-1 从「解析不出带指引报错」变为可用**(v0.4.47);③ verify 三镜像(hex/axf-1130、
> hex-1030backup)halt 态全 FAILED——**板上固件与三个已知镜像都不匹配**,flash_write halt 行为
> 的真烧验证需先定"烧哪个版本"(固件发布决策,等用户拍板);④ 其余全绿:connect 认芯
> (0x344→AT32F403A)+双 bank 布局、向量表读、s_po@0x20000069/s_ax@0x2000150c 符号读写路径、
> halt/resume、降级探针 5 发未触发(偶发,e2e 已有确定性覆盖)、C7 慢启动场景未复现(继续挂起)。

### 明确不做(理由在案)

- **C7 就绪判定"连续 3 拍"偏严**(OpenOcdLauncher.cs:251–276):放宽引入"半就绪后端"风险,
  e2e 假后端秒起测不出差异;挂真机批 T,有板子时复现 13–14s 慢启动再定。
- **C11 TrafficLog 同步 Flush 持锁**(TrafficLog.cs:76–78):流量日志是断链排障的证据链,
  后台化=崩溃时丢证据;当前量级(~KB/s)同步 append 影响微小。可靠性 > 微优化,保持现状。

## 批次 D:结构性(可挂起,按需排期)

> **执行记录(2026-12-07)**:D1/D2 已落地(v0.4.46),纯移动/常量收口零行为变更,五门禁全绿
> (单测 479 / e2e 55 段 / 预算 25,307 不变)。D3 仍按需挂起。D1 实际拆法:Win32Job(interop
> 整段)与 OutputRingBuffer(环形缓冲+差分切片/截尾纯函数)两个新文件,Launcher 保留
> MaxBufferLines 公开常量(BackendTools/BackendSession 消费)与 CapturesProcessOutput(进程
> 状态属生命周期,不属缓冲);TailLines/SliceNewLines 随缓冲迁走,测试引用同步更新 9 处。
> D2 范围勘定:非权限类键(interface_cfg/host/port 等只在 OcdConfig 单文件出现)刻意不收编
> ——单一文件内的字面量没有漂移面,收编反而增加间接层。

- **D1 拆 OpenOcdLauncher.cs(547 行)**:`Win32Job`(456–538 interop 整段)+ `OutputRingBuffer`
  (360–409)独立文件,其余瘦身;纯移动零行为变更。
- **D2 ConfigKeys 常量类**:权限键名 4 处裸字符串(RuntimePatchableKeys/TrackedKeys/
  SetPermissions 手写 JSON/PermissionGate.Blocked)+ 来源标签魔法串收常量(对齐 OpNames
  先例);与 C4 联动出防漂移测试。
- **D3 BackendSession 进 DI(长期)**:单例网使并行测试只能串行;工具数再涨或测试并行需求
  出现时再做。

## 批次 E:新人文档批(纯文档 + doctor 小改,可与批 A 并行)

> **执行记录(2026-12-07)**:已全部落地。因含 doctor 代码变更,批 E 独立占 **v0.4.43**
> (批 B 顺延 v0.4.44)。E3 实现与预案差异:①生成内容纯函数化 `BuildInitJson()` 并入单测
> (权限块整块不落盘——ocd.json.example 曾把 allow_raw_command 写成 true 的教训直接固化成
> 断言);②e2e 探针契约改**环境无关钉法**(断言 `[FAIL] debug probe` 永不出现,而非 `[WARN]`
> 必出现——插着探针的机器上 probe 检查是 [OK]);③--init 实机冒烟通过(生成/幂等/路径探测)。

| # | 项 | 改法 |
| --- | --- | --- |
| E1 | 快速开始补「4. 发布」+ 真实 CLI 调用 | `dotnet run --project src/Ocdup -- doctor`;发布步(dotnet publish + 冒烟)置于客户端注册**之前**;publish.cmd 定位"维护者发布门禁";前置条件补 Python(仅 e2e) |
| E2 | 平台声明 + OpenOCD 支持矩阵 | 首行"仅支持 Windows 10/11";表格:芯片家族 × 所需发行版(官方 xPack / ArteryTek fork / 自构建 atopenocd-py32)× 是否随项目分发;PY32 烧录须自构建写明 |
| E3 | doctor `--init` + 探针降级 WARN | 复用 DoctorCli.cs:95–124 发现逻辑生成 ocd.json(chip_id_map 留空+回填注释);探针缺失 FAIL→WARN(无硬件 exit 0)。**注意**:e2e 钉了"doctor FAIL→exit 1"契约,断言场景同步(ocd.json 缺失仍 FAIL);退出码语义变化写版本史 |
| E4 | ocd.json.example 修正 | `allow_raw_command: false`(与权限表宣称一致);`flash_max_bytes` 注释掉;chip_id_map 注释改"留空即可,首次 connect 后按 identify 输出回填" |
| E5 | troubleshooting.md + 术语表 | 收拢 KnownIssues/文件锁表(README:414–433)/救板入口;README 顶部 5 行英文 TL;DR + 术语表(DSH/撞机铁律/钥匙板/锁芯板) |
| E6 | 杂项 | 提交脱敏 `LOCAL-MACHINE.example.md`(gitignore 改精确文件名);修 openocd-puya-build.md:31 `pacan` 笔误 |

---

## 执行顺序

```
A0 commit 已修两处 → 批 A(serve 前置) → 批 B → 批 C → 批 D(可挂起)
                      ↘ 批 E 可并行先行(纯文档零风险)
```

版本号:批 A → v0.4.42(csproj 同步 bump,--version 门禁核对);批 B → v0.4.43;批 C → v0.4.44;
批 E 文档随任一批搭车。每批独立 commit + 五门禁全绿收口;B4/B6/B7 属文案契约,e2e 断言逐字
对照不得漂移。

## 验收(第六轮收口时)

- 五门禁:build 0 警告 / 全量单测 / e2e 全段 / 面板四套件 / 预算 ≤ 25,500;
- 批 A 专项:闸归位回归测试在位;Restart 持闸并发单测在位;
- `grep -n "WaitAsync" src/Ocdup -r --include=*.cs` 逐处核对"拿闸即进 try"形状;
- 批 B 专项:15/10/3/2×20 等重复计数归零(改抽助手后 grep 复核);
- 批 E 专项:新人路径演练——照 README 自上而下 clone → build → doctor --init → publish → 注册,全程无死链、无"命令找不到"、无"注册不存在路径"。
