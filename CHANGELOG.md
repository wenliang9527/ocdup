# Changelog

Ocdup 完整版本史（自 v0.4.30 批次起；更早的历史合并在下方里程碑条目里）。
README 的「项目状态」只保留里程碑与最近三版摘要，**每批的完整实现细节都在这里**——
本文件由 docs/audit-2026-12-07.md P1-8 从 README 迁出（v0.4.49 起）。

格式说明：新批在最上；每批标题带版本与落地日期（早期条目日期缺考的不标注）。

## v0.4.53（2026-12-07）P2-8 销项批（audit-2026-11-01 最后一件真账）+ 池参议复核 revise 收口

- **RttCli.RunCoreAsync（146 行）拆编排器 + 5 阶段助手**：SetupControlBlock / StartAndConfirmControlBlock（游标基线 + 扫描三出口 NotFound/Ctrl+C/超时语义逐字保留）/ PrintChannels / StartServer / ConnectDataPort / Stream；stderr 文案、退出码家族、ConfigureAwait 全保留，纯函数面未动。
- **WatchCli.RunAsync（130 行）拆三件**：`ResolveWatchableSymbols`（internal 纯函数，TextWriter 注入可测）、`WriteBanner`、`SampleLoopAsync`（返回 (Samples, BackendLost, Cancelled)）。
- **复核抓到拆分引入的真回归 P1-1（必修）**：Ctrl+C 时 OCE 从 SampleLoopAsync 穿出 → 调用方元组赋值整体不完成 → `done` 行恒打 `done: 0`（复核双版本同夹具对照实证：23 拍后取消，旧版 done: 23 / 首版 done: 0；e2e 只钉 --count 路径，Ctrl+C 收尾是自动化盲区）。修 = 循环内捕 OCE、累计值随元组带回，RunAsync 依 Cancelled 打 halt 提示；回归钉 1 件（假通道第 3 拍后取消，断言累计 3 不丢）。
- **随修 P3-1**：ConnectDataPortAsync 异常路径释放自建 TcpClient（拆分前由 RunCoreAsync 作用域 `using` 栈展开兜底，拆分后所有权成功返回才移交——`catch { Dispose; throw; }`）；**P3-2** 注释随修同步校准。
- **.gitignore 回补 `%SystemDrive%/`、`.agent-bus/`**（v0.4.51 P2-19 收尾勘误：删防御规则时产生机制仍在，目录实测重生；%SystemDrive% 图标缓存垃圾 964KB 已删）。提交纪律维持显式点名文件。
- 复核检单入库：[docs/review-t0453-P2-8-split.md](review-t0453-P2-8-split.md)（池参议 dsh-d0ed，L1 省审——逐行机械比对 + HEAD 独立 worktree 双构建同夹具行为对照；verdict revise → 修毕复跑门禁）。
- 测试 507→**511**（ResolveWatchable 3 件 + Ctrl+C 回归 1 件）。
- 门禁：build 0 警告（warnaserror）/ 511 / e2e 55 段 exit 0 / 面板 4 套件 ALL PASS / 预算 15,799 ≤ 25,500。

## v0.4.52（2026-12-07）清账批（audit-2026-11-01 历史遗留：P2-1/P2-4/P2-3）

- **P2-1 capture 包裹层完整性**：run_command 先按**整条命令**做花括号配对校验（`BracesBalanced`，引号内花括号按字面量、`\` 转义支持）——不配对 `}` 会提前闭合 `capture { … }` 包裹层使其后文本在包裹层外执行（分类所见 ≠ TCL 所执行），不配对 `{` 吞掉包裹层收尾致应答错位；双向都 BLOCKED 带指引。按整条计而非按段计——`;` 可能落在花括号内，按段计会误杀 `script { a ; b }`。`$var` 维持 P3 残留原判（利用它需先在同会话布置变量，raw 通道有 allow_raw_command 授权闸）。
- **P2-4 应答缓冲封顶**：`MaxReplyBytes = 8 MB`——终止符迟迟不来时把静默 OOM 面变成一句可诊断的通道故障（对端卡死 / 非 OpenOCD 进程占口）；触顶走脏标记作废通道。
- **P2-3 核实销项**：取消路径的 openocd 是「能工作的监听」，下次 connect 按 external-listener 语义收养（v0.4.35 F-3 设计意图）；进程退出必触发 `OnProcessExit → Stop()` 取走清零 handle，新 Launch 只在 probe 失败时发生 = 旧进程已退——覆盖泄漏与不回收两向量均被现有设计闭合，不加代码。
- **P2-8 维持挂起**：RttCli 478 行 / WatchCli 367 行（纯维护性，不在这批凑数）。
- 测试 502→**507**（花括号配对 4 件 + 应答封顶 1 件——fake 服务端加 endless 模式；旧替换用例中「不平衡 `}` + 替换」夹具拆为独立断言：包裹层完整性先于分类，两道闸都在、按破坏面排序）。
- 门禁：build 0 警告 / --version 0.4.52 / 507 / e2e 55 段 exit 0 / 预算 15,799 ≤ 25,500。

## v0.4.51（2026-12-07）P2 杂项批（docs/audit-2026-12-07.md P2-16/17/18/19/20）

- **P2-16** SvdTools 缓存加条目上限 `MaxCachedSvds=4`（按 mtime 最旧淘汰，批 C8 同款教训不碰 Keys.First()）——与 ELF 缓存 `MaxCachedElves=8` 策略对齐，消「同程序两套缓存策略」维护陷阱。
- **P2-17** 断链文案证据纪律一致性：`The command WAS dispatched to OpenOCD` → `was handed to the control channel`——cmd 落账先于写 socket，写失败边界上「已下发」是过度断言；字节是否出门以回读/重试定案（e2e 未钉该句，零漂移）。
- **P2-18** `docs/panel-ui/` 10 张 v1.3.x 截图（0.9MB）从「无引用孤儿」转为 dsh 面板 README 的版本演进视觉索引。
- **P2-19** `global.json` 钉 SDK 8.0.421（rollForward latestFeature）+ `measure_tools.py` 路径可被 `OCDUP_DLL` 覆盖（与 e2e 同款约定，消 Debug 硬编码隐式耦合）。
- **P2-20** `.gitignore` 清理历史会话残留规则（`%SystemDrive%/`、`undefined/`）。
- 门禁：build 0 警告 / 502 单测 / e2e 55 段 exit 0 / 预算 15,799 ≤ 25,500。

## v0.4.50（2026-12-07）两段式描述批（docs/audit-2026-12-07.md P2-15，预算重构）

- **工具描述两段式**：30 个工具的 `[Description]` 收敛为「一句能力 + 关键闸门/结论指针」；判定词表/闸门条件/真机边界/工作流细节**原文逐字**迁入 `HelpCatalog`（30 条，零信息丢失），新 `help` 元工具按名取用（无参 = 一行式目录；带名 = 完整契约 + 反射组装的参数表）。
- **LLM 每会话固定 token 税 25,423 B → 15,799 B（-38%）**，预算门禁余量 193 B → **9,701 B**——「既紧又不敢改」的最坏组合解除；新工具不再被迫做无关的措辞削减。
- 概览与参数表用**反射实时组装**（attributes 单一真源零漂移）；防漂移测试 5 件（31 工具面/全描述 ≤300 字符的瘦身护栏/目录与工具面互锁——唯一豁免 help 自身/概览全覆盖/详情含判定词表）。
- 工具面 30→**31**（+help）：e2e 工具面断言、README 工具一览、SKILL.md 总览表同步。
- 机械改造踩坑：属性定位脚本初版在「模式结尾即 `[Description(` 处」又向后找下一个 `[Description(`，30 个短描述整体错位写进下一工具槽位 + 漏吞 `]` 留双括号——build 820 错当场拦下，git checkout 还原后修正重跑（错位检查：抽查 disconnect/flash_write 对位 + 后续 502 测试全绿）。
- 门禁：build 0 警告 / --version 0.4.50 / 单测 497→**502** / e2e 55 段 exit 0 / 预算 15,799 ≤ 25,500 / 面板四套件 250。

## v0.4.49（2026-12-07）P1 批·交付面收尾（audit-2026-12-07 P1 六项）

- **P1-8 CHANGELOG 迁移**：README 版本史整段迁出至本文件，README 只留里程碑 + 最近三版摘要；顺带补 CONTRIBUTING.md（五道门禁怎么跑 / 提交纪律 / 发布流程）。
- **P1-9 DSH 面板内存上界**（tools/dsh-ocdup-panel v1.5.3→**v1.6.0**）：入库单条 text 二次截断 2 KB（`STORED_TEXT_MAX`，len 仍记日志原始体积）+ 内存环默认 5000→**2000**（最坏 40 MB UTF-16 → ≈8 MB 确定性上界）+ 无人访问 3 分钟后巡检 400 ms→2 s 降频（setInterval 改 setTimeout 链，所有路由 noteAccess 续期，teardown 同步 clearTimeout；测试全经 env 覆盖常量，不受默认值变化影响）。
- **P1-10 BackendTools/ExecTools 切面单测**（两文件曾是覆盖率双 0%）：`FormatHaltReport`/`FormatResetReport`/`CoreRegLine`/`FormatCoreRegs`（A-9 真机形态 `pc (/32): 0x08005896` 逐字入测）、connect 附带探测降级文案四形（`IdentifyOfflineNote`/`IdentifyDroppedNote`/`FlashLayout*`——e2e 覆盖不到的超时分支，文案断言钉契约）、`FormatTargets` 三形（空/摘要/原文回退）、构建指纹形态；单测 482→**497**。
- **P1-11 测试依赖升级**：Microsoft.NET.Test.Sdk 17.8.0→**18.0.1**、xunit 2.5.3→**2.9.3**、xunit.runner.visualstudio 2.5.3→**2.8.2**——传递引入的 System.Net.Http 4.3.0 与 System.Text.RegularExpressions 4.3.0 两个 High 漏洞（`--include-transitive` 复核）清零。
- **P1-12 工程护栏**：`Directory.Build.props` 开 `TreatWarningsAsErrors`（0 警告从习惯变门禁）+ `.editorconfig` 基础格式约定（不做构建期格式强制）。
- **P1-13 构建指纹**：`--version` 与 status 运行报告带 `mvid` 前 8 位（`BuildInfo`，Deterministic 构建下同源同值）——「升级到底生效没有」从猜变成一句话；单文件发布下不依赖 Assembly.Location。
- 另：`docs/serve-mode-design.md`（serve v0.5.0 设计稿修订 v2）经作者定案收编入库，round6-plan 悬空引用消除。
- 门禁：build 0 警告（warnaserror 生效）/ --version 0.4.49 / 单测 **497** / e2e 55 段 exit 0 / 预算 25,423 ≤ 25,500（描述零改动）/ DSH 面板四套件 250 + zcode 面板三门禁。

## v0.4.48（2026-12-07）审查快赢批（docs/audit-2026-12-07.md P0 七项落地）

- **发布收敛单文件**：publish.cmd 发布步加 `-r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded` + 发布前 `rd publish` 清残留（`.hotold-tmp-*` 不再进产物）——46 文件/6.0MB → **1 个 ocdup.exe**（DebugType=embedded 保 traceback 行号，不用 none；旗标走 publish 参数不动 csproj——全局 RuntimeIdentifier 会把 Debug 产物挪进 win-x64/ 子目录、断 e2e/measure_tools 路径；踩坑记录：`EnableCompressionInSingleFile` 在 net8 框架依赖单文件上 NETSDK1176 不支持，捆绑压缩只限自包含发布，已撤）。
- **README 数字校准**（435→482 单测、自相矛盾的 52/50→55 检查段）+ 通用注册示例 `publish/ocdup.dll` → `publish/ocdup.exe`（单文件后 dll 不存在，照旧文档注册=启动失败）+ 发布命令行同步单文件旗标。
- **CI 加 zcode-panel job**（npm ci + tsc + 三测试文件 + `git diff --exit-code dist/`——此前 ZCode 面板完全在 CI 外，解析层回归与忘 rebuild dist 全靠人肉）。
- flash_write 描述补 `command_timeout_seconds` 指引（大镜像/慢时钟超默认 60s 命令超时，预算 25,307→25,423 ≤ 25,500）。
- **ocd.json.example 撤陷阱行**：`flash_allowed_paths: ["build/"]` 删除（默认不限；Keil 产物在 Objects/、Output/——照抄示例=第一次烧录必 BLOCKED；dump_allowed_paths 默认本就是 dumps/ 保持原样；加 `//whitelists` 注释键交代两默认）。
- round6-plan 对 serve-mode-design.md 的引用标注「本地 WIP 未入库」（同日后续定案收编，见 v0.4.49）；审查报告全文入库 `docs/audit-2026-12-07.md`（P1/P2 路线图）。报告勘误：称 dump_allowed_paths 默认 []（不限）不准——代码默认 `dumps/`（OcdConfig.cs），README 权限表本来就对。

## v0.4.47（2026-12-07）真机批 T（AT32F403AVGT7 真机执行）

- **A-9 定案**：halt 态裸 `reg pc` = `pc (/32): 0x08005896`（冒号+(/32) 结构如注释所记，值 8 位 hex——此前记载的 10 位形态未再现，解析代码无需动，注释已修正；附带实测 running 态 fork 报 "Could not read register"，ocdup 只在 halt 后读寄存器，不受影响）。
- **F-2 定案+修复**：fork 的 `flash info` 不打逐扇区行、只有 `sector num: 0x100` 摘要行——CountSectors 加摘要行 fallback（hex/decimal 都认、`#` 行优先，真机原文逐字入测 +3 用例），**fork 上 flash_erase_sector 默认 last=-1 从「解析不出带指引报错」变为可用**。
- 真机全链只读验证绿：connect 认芯（DEV_ID 0x344→AT32F403A）+ 双 bank 布局、向量表读写、符号层（s_po@0x20000069 / s_ax@0x2000150c，120 变量按名可查）、halt/resume、read_memory 降级探针 5 发未触发（偶发，e2e 已有确定性覆盖）、C7 慢启动未复现（继续挂起）。
- **板上固件与三个已知镜像全不匹配**（halt 态 verify 三连 FAILED）→ 用户拍板后同日烧 11-30 Fillingtooling.hex：flash_write 默认 halt 行为真烧验证完成（pre-halt→擦 18 扇区→写 101,886 字节→read-back 一致→reset run→`OCDUP-RESULT: flash-write=OK`，1.8s）；烧后 halt 态 verify 新镜像 **OK**（36,208 字节 CRC @603 KiB/s）/旧镜像 FAILED（版本变更实证）。
- 单测 479→**482**。

## v0.4.46（2026-12-07）结构拆分批（round6-plan 批 D，D3 仍挂起）

- **D1** OpenOcdLauncher(547 行)拆三件：`Win32Job`（Win32 Job Object interop 整段独立成文件）+ `OutputRingBuffer`（环形缓冲+差分切片 SliceNewLines/截尾 TailLines 纯函数随缓冲迁走，测试引用同步更新 9 处）；Launcher 保留 MaxBufferLines 公开常量与 CapturesProcessOutput（进程状态属生命周期）。
- **D2** `ConfigKeys` 常量类（对齐 OpNames 先例）：权限键名收口四处散布（RuntimePatchableKeys/TrackedKeys/ConfigTools 手写 JSON/PermissionGate.Blocked 的 setting 名）+ 来源标签常量化（"(default)"/"(runtime)"/"(runtime via set_target)"/"env OCD_READONLY"/"ocd_json_error"）；非权限类键刻意不收编（单文件字面量无漂移面）。
- 纯移动/常量收口零行为变更，单测 479 / e2e 55 段 / 预算 25,307 不变。

## v0.4.45（2026-12-07）正确性小项批（round6-plan 批 C，十项落地+三处勘误）

- **C1 双保险**：read_memory 超过 int 范围（count×width >2 GB）前置拒绝（原先字节降级路径 `(int)totalBytes` 会静默截断为负，mdb 带负 count 下发）+ 配置层 `memory_read_max_bytes` 上限 int.MaxValue（TakeLong 加 max 参数，报错带「大快照走 dump_memory」指引）。
- **C2** dump 哈希/预览整段异步化（64MB 级同步读循环曾占死线程池线程）。
- **C3** 未知首参不再静默落 stdio 挂起（拼错子命令直接报错 exit 2，无参数=stdio 不变，行为变严）。
- **C4 行为级防漂移测试**（白名单 10 键逐一打可观测补丁值+互锁断言；现状无 bug，防「加键忘接 ApplyFrom」漂移口）。
- **C5** WithRuntimeChanges/WithTargetChange 四个集合字段显式拷贝断开别名陷阱（+2 单测）。
- **C6** ProbePortAsync 调用方取消不再吞成「端口不通」（linger 循环取消语义恢复）。
- **C8** ELF 缓存按 mtime 最旧淘汰（注释与实现一致化）。
- **C9 勘误**：单字 `Extract(uint,…)` 并非死代码（long[] 重载 1 字快速路径在调它），只修正注释。
- **C12** rtt 数据端口重试补 IOException/ObjectDisposedException；**C13** doctor 透传取消令牌。
- 单测 475→**479**。

## v0.4.44（2026-12-07）样板收敛批（round6-plan 批 B，八项落地+B1 勘误撤回）

- **B1 撤回（审计勘误）**：15 处 catch 里 9 处「纯样板」的 try 体实际都组装带头报告（halt issued/flash banks/ran:），扁平化 ExecuteSafeAsync 会把失败输出从裸 ERROR 变「成功头+错误体」——契约变更非零风险收敛，根治挂长期结构题（D3）。
- **落地八项**：进度泵 `FlashProgress.RunWithPumpAsync`（3 处合一）、SvdTools `ResolveRegister`（2×20 行前导合一）、`Parsing.HexAddressError/HexWordError`（11 处文案合一，样例值参数化）、`Parsing.LooksLikeFailure`（两份合一）、read_memory JSON `JsonReadReport`（正常/降级两段合一）、`PermissionGate.ReadOnlyUnlockHint` 常量、BackendSession 9 处端点手写改 `Endpoint(cfg)`、`CliPrelude`（watch/rtt/burn/verify 四胞胎前导合一）。
- 收益在单一真源非行数（净 +199/−193 持平）；文案契约零漂移的直接证据=e2e 55 段全绿。

## v0.4.43（2026-12-07）新人体验批（round6-plan 批 E）

- **doctor `--init`**：自动生成最小安全集 ocd.json（自带说明注释、绝不覆盖已有；生成内容纯函数化+断言钉死——权限块整块不落盘防漂移、chip_id_map 留空待首次 connect 回填 DEV_ID）。
- **探针缺失 FAIL→WARN**（纯软件环境可拿 exit 0 绿灯；e2e 契约改环境无关钉法：探针检查永不 FAIL）。
- **README 快速开始重构**：平台声明（仅 Windows 10/11）+ OpenOCD 支持矩阵 + 补「4. 发布」步 + 真实 CLI 调用方式 + 英文 TL;DR 与术语表。
- 新增 **docs/troubleshooting.md**（KnownIssues 速查表/断链语义/文件锁/BLOCKED 解除/救板入口收拢）。
- **ocd.json.example 安全默认修正**（allow_raw_command true→false、flash_max_bytes 1MB→0、chip_id_map 改「留空回填」）；LOCAL-MACHINE.example.md 脱敏模板入库。
- 单测 473→**475**。

## v0.4.42（2026-12-07）并发收口批（round6-plan 批 A，serve 动工前置）

- **P1 心跳闸许可泄漏修复**：ProbeIdleAsync 判空 return 曾在 try 之外，并发作废命中即永久泄漏 `_channelGate` 许可（之后全部命令挂死且被 Timer catch 吞掉）。
- **P2「定向失效」死分支删除**：ExecuteAsync catch 里 `used.Client` 恒 default，`else Invalidate()` 把「失败与清理之间」并发新连接一起杀掉——正是 v0.4.31 要防的竞态原样回归；失效统一由 ExecuteOnceAsync 的 catch 负责。
- **RestartAsync 全程持 `_connectGate`**（AcquireAsync 拆闸壳+`AcquireCoreAsync` 无闸内核——闸不可重入，持闸走闸壳会自死锁），set_target 并发不再杀刚拉起进程。
- 闸纪律回归测试四件（ChannelGateDisciplineTests，假 TCL-RPC 服务端）；单测 469→**473**。

## v0.4.41（2026-11-02）现场实战批3·符号工作流与技能沉淀（含复核收尾）

- SKILL.md 新增『符号层 L1 实战纪律』（**list_variables「无用」系现场误诊**：工程 objects/*.axf 里业务变量全部按名可查；禁手工 fromelf 地址簿）；烧录守则补前置 halt 默认行为。
- 插件 0.4.8→**0.4.9**；复核收尾：csproj Version 0.4.38→**0.4.41**（三批 commit 已标版本但程序集漏 bump）、KnownIssues 补中文 Windows socket 消息模式。

## v0.4.40（2026-11-02）现场实战批2·观测与错误可操作性

- watch 骑字界截断修复（`(addr&3)+size>4` 跨两字读，e2e 断言翻转钉死）。
- 断链文案从「可能已生效」升级为确定性证据（流量日志有 cmd 无 rsp = 已下发、效果未确认，写类重连后回读定案）。
- 新增 `KnownIssues` 已知故障表（DP cannot read IDR=目标断电/SWD 断线等，命中附行动指引）。
- 单测 449→**468**。

## v0.4.39（2026-11-02）现场实战批1·写路径与烧录安全

- `write_memory` 增 `verify` 回读比对参数（不一致 ERROR 带地址/期望/实际）。
- `flash_write` 前置 halt 默认开（撞机铁律入编排；burn CLI 加 `--no-halt`）。
- `read_memory` 宽读失败自动降级逐字节重试（json 小端重组）。
- e2e 53→**55** 段；单测 435→**449**；描述 24,708→**25,307 B**。

## v0.4.38（2026-11-01）第五轮发布链加固批

- publish.cmd：发布前检查工作树干净（exit 3）、发布后 `--version` 冒烟并回显版本 + commit sha。
- 排掉一枚环境雷——脚本里的 `find` 在 Git-Bash 派生 PATH 下会命中 GNU find（锁检查静默失效/递归扫全盘卡死），锁检查与计数全部改 findstr + 纯 cmd 计数。
- CI 加 concurrency 组（同 ref 旧跑自动取消）+ NuGet 缓存。

## v0.4.37（2026-11-01）第五轮重构批

- op 字符串契约单一真源 `OpNames`（40+ 处调用点 + ReplaySafeOps 白名单全部引用常量）。
- SvdTools 弃工具名别名、寄存器读写按真实工具名归属流量；read_peripheral_register 显式入重放白名单。
- Parsing/ResultTag/TrafficLog/Tcl 四个叶子助手下沉 `Ocdup` 根命名空间，**Backend→Tools 与 Launcher→Backend 两处循环依赖解除**。

## v0.4.36（2026-11-01）第五轮 e2e 补强批

- e2e print-only 段全部补最小断言（工具面 30 工具精确钉死、BLOCKED/read_only 家、raw 命令替换封堵端到端回归）；flash_erase_sector 快乐路径入 e2e；watch/doctor CLI 首次入 e2e；假后端 banks 改真机 `#N :` 双 bank 形态。
- 检查段 →**52**（此后 v0.4.39 起 55），全段带断言。

## v0.4.35（2026-11-01）第五轮快赢批（docs/audit-2026-11-01.md）

- raw 通道封堵 `[...]` 命令替换绕过（含 `[` 段一律 BLOCKED，F-1）；flash_erase_sector 的 last=-1 弃字面量 token 改 probe + 数扇区表（F-2）；断链重放一律不自动拉起后端（F-3）；watch --halt 的 halt 窗口 Ctrl+C 也补发 resume（F-4）；工程卫生（undefined/ 清理 + wireless cfg 入库 + tag v0.4.34）；文档校准（F-11）。
- 描述 24,570→**24,708 B**；单测 424→**435**。

## 串帧修复（94fc133，v0.4.34 后续）

- TCL-RPC「半次往返毒化连接」修复：取消/超时后迟到的应答被定向作废，不再错位传染（现象「读什么都返回同一条旧值」）；单测 408→**424**。

## DSH 面板 v1.5.3

- 读 `OCDUP-RESULT` 机器结论行上色/判红 + 修「烧失败画绿✓」；断言 234→**250**（client 169→185）。

## v0.4.34（2026-10-24）第四轮批次B（A-10 契约变更）

- flash_write / verify_image / dump_memory 输出**末行机器可读结论** `OCDUP-RESULT: <op>=<verdict>`（flash-write 五态 / verify 三态 / dump OK·PARTIAL；人读文本一字不动，早退 ERROR/BLOCKED 不带此行，CLI 仍走退出码族）。
- 描述瘦身二期：24,900→**24,570 B**；e2e 钉死全部七种标记形态；插件 0.4.8（SKILL.md 同步标记语法）。

## v0.4.33（2026-10-24）第四轮批次A（docs/round4-plan.md）

- TryParseHex 拒带符号 hex；launcher host/transport 进 TCL 前转义（配置侧注入面收口）；ConfigStore 读-改-写单锁；doctor 探测进程补 Dispose；插件面板版本单一源（0.1.0→0.3.0）；DSH 面板 test.js 无参跑全四套件（v1.5.2）；e2e 补非对齐 read/write_variable 场景；CI 第五道门禁：工具描述字节预算 `--budget 25500`。

## v0.4.31–v0.4.32（2026-10-24）第三轮复查（docs/audit-2026-10-24.md）

- watch --halt Ctrl+C 窗口收尾 resume 必达（不再残留 halted）+ watch 退出码对齐家族；bp 五件 op 各归其名；read/write_variable 非对齐地址修复；SVD 数组寄存器 `[%s]` 按名可达 + svd_path 损坏时报真因；BackendSession 定向失效（不再误杀并发新连接）；工具描述瘦身 25,963→24,900 B。

## v0.4.30 全项目优化轮

- burn/flash_write 的读回判据与 verify_image 对齐（CRC 起不来 = INCONCLUSIVE，不再误报不匹配）；watch csv 形态人读信息改走 stderr；raw 通道补断点/观察点分类（bp/wp 归 allow_exec）；ELF 符号解析加 mtime 缓存 + dump 哈希/预览单趟读。
- **M-bp 断点/观察点五件落地**（30 工具；2026-10-19 真机核定：length 恒下发、运行态仅硬件断点可设、观察点全清走「列出逐个删」）；`ocdup --version`/`--help`。
