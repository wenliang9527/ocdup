# CONTRIBUTING

个人维护的项目，但门禁与纪律是硬的——按本文件走可以避免大部分来回。
完整版本史见 [CHANGELOG.md](CHANGELOG.md)；排障见 [docs/troubleshooting.md](docs/troubleshooting.md)。

## 五道门禁（每批提交前全绿）

| 门禁 | 命令 | 期望 |
|---|---|---|
| 构建 | `dotnet build Ocdup.sln --nologo -v q` | 0 警告 0 错误（`TreatWarningsAsErrors` 已开，警告即失败） |
| 单测 | `dotnet test Ocdup.sln --no-build --nologo -v q` | 全绿（当前 497） |
| e2e | `python tools/e2e_fake_backend.py` | 55 段 exit 0（假 TCL-RPC 后端 + 真 MCP stdio 会话） |
| 面板 | `cd tools/dsh-ocdup-panel && node test.js` | 四套件 250 断言；ZCode 面板另跑 `npm run typecheck && npm test && npm run build && git diff --exit-code -- dist/`（dist 入库，忘 rebuild = CI 红） |
| 描述预算 | `python tools/measure_tools.py --budget 25500` | ≤ 25,500 B（当前 **15,799**，余 9,701 B——v0.4.50 两段式后宽松；细节写 `HelpCatalog`，attributes 只留一句能力，别往回塞） |

CI（`.github/workflows/ci.yml`）跑同一套：build-test / panel-tests / zcode-panel 三个 job。

## 提交纪律

- **每批一个 commit，版本号同步 bump**（`src/Ocdup/Ocdup.csproj` 的 `<Version>`；
  `--version`/MCP ServerInfo 取程序集版本，漏 bump = 治具与排障全部失真——v0.4.41 曾专门补课）。
- commit message 沿袭仓库风格：一行中文长消息，包含「改了什么 / 为什么 / 证据（门禁数字）」。
- 行为变化必须带测试（单测或 e2e 段）；**输出文案是契约**——e2e 钉死的形态逐字不得漂移。
- 文档数字（单测数/段数/断言数）随批更新；版本史写 CHANGELOG.md（README 只留里程碑与最近三版摘要）。
- 审计类结论（「纯样板」「死代码」「静默失效」）必须落地时逐点核实——历史上 B1/C4/C9 三起
  审计前提有误都在落地核实阶段拦下（见 CHANGELOG v0.4.44/v0.4.45）。

## 发布流程

1. 五门禁全绿 → commit → `git push`。
2. `git stash push -u`（脏树检查把未跟踪文件也计入，自己的 WIP 文档先挪开）。
3. 处理占用 `publish\ocdup.exe` 的客户端进程（DSH/ZCode 的 MCP 子进程；
   `tasklist /FI "IMAGENAME eq ocdup.exe"`）。
4. 仓库根跑 `cmd //c publish.cmd`：干净树检查 → Release 全量单测 → 清空 publish\
   （残留临时文件死在这里）→ 单文件发布（1 个 ocdup.exe，win-x64 框架依赖，
   embedded pdb 保 traceback 行号）→ 冒烟回显版本 + mvid + commit sha。
5. `git stash pop` 恢复 WIP；重启客户端，新会话加载新构建。
   「升级到底生效没」：`ocdup --version` 或 `status` 输出里的 mvid 前 8 位与发布冒烟回显比对。

## 代码约束速记

- MCP 工具参数绑定按 C# 参数名 camelCase **精确匹配**（snake_case 静默变 null）。
- 工具 op 名走 `OpNames` 常量；权限键名走 `ConfigKeys`——单一真源，别写裸字符串。
- 拿闸（`SemaphoreSlim.WaitAsync`）即进 try，提前 return 必须在 try 内（闸纪律，v0.4.42 教训；
  闸不可重入，持闸再走闸壳 = 自死锁）。
- 后端单例 + 6666 单实例：并发设计全部围绕「单探针物理排他」语义（详见 README 不变量一节）。
