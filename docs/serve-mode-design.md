# ocdup serve 模式设计 — MCP Streamable HTTP 常驻服务

> 状态:**不执行**(2026-12-07 作者定案:本工具只在烧录调试时使用,常驻形态收益不成立——spawn 痛点在 MCP 作用域下沉到工作区配置后已大幅缩小,不值得为它养 24/7 进程)。本文档留档:分析框架与 OpGate 串行闸设计仍有效,若未来使用模式变化(多机/长时观测)可重启评审;PR-0 预检曾实测服务端半边(SDK stateless 进度内联 3/3),结论在案,预检项目已删(git 历史可溯)。
> 关联:ZCode 黑框/闪窗问题(feedback #363 windowsHide、#1049 池化)、本机实测见下

## 1. 背景与量化收益

ZCode 桌面端(3.17.2)按会话生命周期整池重启 stdio MCP 服务器,单机实测(2026-11-05):

| 指标 | 现值 | serve 模式后 |
|---|---|---|
| ocdup 进程 spawn(ZCode 视角) | **48 次/日** | **0 次**(daemon 1 次/日,常驻) |
| 会话激活触发的整池重建 | 46 轮/日,每轮 9–14 个 stdio spawn | HTTP 连接,无进程操作,零闪窗 |
| OpenOCD 后端连接 | 会话切换即断,切回重连 | **跨会话保持**(探针连接、halt 状态、SVD 加载、flash 布局探测全部存活) |
| 每次会话切换 ocdup 贡献的闪窗 | 1 窗 × 46 轮 | 0 |

附带收益:OpenOCD 后端状态(bank 探测结果、SVD 已加载、断点)不再随会话切换丢失——这对烧录调试工作流是实质改善,不只是闪窗问题。

## 2. 结论先行

新增 `ocdup serve` 子命令:用 `ModelContextProtocol.AspNetCore` 包以 **Streamable HTTP** 传输在 `127.0.0.1:7788` 常驻监听,复用现有 `WithToolsFromAssembly()` 工具集与 `BackendSession.Instance` 单例后端,工具方法本体零改动,实质代码变更收敛为三处:serve 组装、OpGate 串行闸(D2)、配置逐请求重读(D8);ZCode 侧把 ocdup 从 `type: stdio` 改为 `type: remote` 指向该端口。stdio 模式保留为默认,serve 为可选。

## 3. 现状盘点(有利条件)

- **net8.0 + ModelContextProtocol 2.2.0**:官方 C# SDK,`ModelContextProtocol.AspNetCore`(同 2.x 线)提供 HTTP 传输:`WebApplication` + `WithHttpTransport()` + `app.MapMcp("/mcp")`。
- **状态模型天然匹配**:全部工具经 `BackendSession.Instance`(进程级单例)与 `ConfigStore.Instance`;stdio 模式本来就只有一个客户端,单例 = "一个后端、N 个客户端"形状,HTTP 多客户端不需要改状态归属。
- **已有串行化原语**:`BackendSession` 内 `_connectGate`/`_channelGate`(SemaphoreSlim)、`TclRpcClient._gate`——RPC 层已串行,缺的是工具级互斥(见 D2)。
- **子命令模式成熟**:Program.cs 已有 watch/rtt/burn/verify/doctor 的分发骨架,`serve` 加一段 `if (args[0] == "serve")` 即可,帮助文本同步更新。
- **客户端能力已验证**:ZCode `type: "remote"`(url)配置本机 parallel-search 天天在跑,无需官方新增任何功能。
- **工具方法不声明 CancellationToken**:客户端断连的取消令牌不会自动传导进硬件操作,D7"持有者不随断连取消"语义天然成立,PR-1 只需把它写成防回归约定。

## 4. 传输选型:Streamable HTTP(不是 SSE)

- MCP 规范已弃用 HTTP+SSE 传输,现行标准为 **Streamable HTTP**(单端点 POST + 可选流)。方案表述与实现都用新标准。
- SDK v2.0+ 默认 `Stateless = true`:每个 POST 自带请求、无 Mcp-Session-Id、无会话 GC。ocdup 没有任何会话级状态(全在单例里),**选 stateless**,最稳。
- 代价:stateless 模式禁用服务端主动发起的请求(sampling/elicitation/roots)——ocdup 工具集不使用这些能力,无影响。
- ⚠️ 待验证项已前置为 **PR-0 预检**(hello-world + 假进度工具,让 ZCode `type: remote` 连一次),开工前一次消掉两个不确定:① flash_write 的 **进度通知**(openocd 日志行转发)在 stateless 下应随 POST 响应流内联送达;② 直证 ZCode remote 客户端讲的是 Streamable HTTP 而非旧版 SSE-only——现只有 parallel-search 在跑的间接证据,不足以定案。若进度不工作,回退 `Stateless = false`(默认 2h 会话空闲超时,亦可接受);若传输形态不对,此为 blocker,暂缓合入。

## 5. 关键设计决策

### D1 进程模型:常驻单进程,两种传输不共存

`ocdup serve` 启动 = Kestrel 监听 + MCP HTTP 端点;stdio 模式行为完全不变。同一进程只跑一种传输。多 ZCode 会话/窗口全部连同一个 daemon。

### D2 工具级互斥:全局 OpGate(新增,唯一的实质代码变更)

现状 RPC 层已串行,但工具层仍可能交错:会话 A 的 `flash_write`(长操作,带进度)执行中,会话 B 插入 `read_memory`/`reset`——TclRpc 闸会交替放行,烧录中途被 reset 是**危险交错**。单探针硬件物理上就是排他的,串行是正确语义。

- 新增 `OpGate`(SemaphoreSlim(1,1)),所有工具入口统一包一层;gate 记录当前持有者(op 名 + 开始时间),busy 文案与 `/healthz` 均引用;
- 策略:**排队等待**,上限 `serve.queueTimeoutSeconds`(默认取 `command_timeout_seconds` 同值;独立成键是因为 RPC 单命令超时 ≠ 队列等待上限,语义解耦),超时报 busy 错误,文案注明"op X 自 T 时刻起正由另一会话执行";
- 排队期间若有 progress token,先发一条"等待中"进度,避免客户端以为卡死;
- 排队等待绑定客户端断连令牌(RequestAborted),断连即取消并释放队列槽位;持有者不绑定(见 D7);
- 只读状态类工具(`status`/`flash_info`)可走快速通道(只抢 RPC 闸,不抢 OpGate)——第一阶段先全部串行,收益出现后再优化。

### D3 环境解析:daemon 自己找 openocd

现在 `OCD_BIN`/`OCD_SCRIPTS` 由 ZCode 的 env 提供;daemon 脱离 ZCode 运行(计划任务/手动终端),拿不到这套 env。改为解析顺序:**环境变量 → ocd.json 新增可选键 `ocd_bin`/`ocd_scripts`**。doctor 五项检查增加"daemon 视角"的环境检查。

### D4 单实例与版本闭环(quick-send 的教训直接复用)

- **先 bind,失败后再查 `/healthz`**(healthz-then-bind 存在 TOCTOU 竞态:两进程同时启动会双双判定无 daemon)。bind 成功 = 正常启动;bind 失败按 healthz 结果三分:
  - 同版本健康 daemon → 打印"daemon 已在运行 (vX.Y.Z)"并退出 0(幂等,适合自启任务反复拉起);
  - 版本不一致 → 警告"daemon vX 运行中,磁盘是 vY,升级后需重启 daemon"并退出 1;
  - 异进程占口(healthz 不可达或响应非 ocdup)/ 占口但无响应(僵死 daemon)→ 分别报错退出 1,后者附 taskkill 排查指引。
- `/healthz` 返回 `{ version, backendState, currentOp, uptimeSeconds, configPath }`,**豁免 token**(幂等检查依赖它,内容不含敏感信息)。
- 升级流程(手动,不做热重启):停止 daemon → `publish.cmd` → 启动 daemon;重启后已连接 ZCode 会话能否自动恢复,先实测(验收 9)再写入升级指引;doctor 增加"磁盘 exe 版本 vs daemon 版本"比对,不一致时提醒。
- `.version` 锁文件方案不引入——端口 + healthz 已闭环,不再叠加机制。

### D5 安全:只许回环

- Kestrel 默认绑定 `127.0.0.1`;`serve.host` 配置**注释里明确警告**不要绑 `0.0.0.0`(flash/erase 暴露到局域网)。
- 回环绑定不触发 Windows 防火墙首用弹窗(实测回环豁免)。
- **Origin 校验(MCP 规范建议项)**:携带 `Origin` 头且值不在 `serve.allowedOrigins`(默认空)的请求一律 403。浏览器跨站请求必带 Origin、合法 MCP 客户端不带;回环绑定挡不住网页 JS 打 localhost(Chrome PNA 挡大半、非全部),一行中间件的成本挡住剩余面。
- 可选 `serve.token`:启用后要求 `Authorization: Bearer <token>`(`/healthz` 豁免,见 D4),ZCode remote 配置支持自定义 headers 则填,不支持就保持无 token + 回环 + Origin 校验(本机个人开发机的合理基线)。
- 现有破坏性操作闸门(`allow_flash_erase`、read_only 等 ocd.json 权限体系)原样生效,daemon 不绕过任何权限;经 D8 逐请求重读,权限改动即时生效。

### D6 生命周期:常驻是特性,不是缺陷

- 默认**不自动退出**——状态保持正是本方案的核心收益。
- 可选 `serve.idleExitMinutes`(0=off):给笔记本/低配机用户留后路,超时自杀后下次 ZCode 连接失败会提示"daemon 未运行,运行 ocdup serve"。
- 自启:提供 `tools/install-serve-task.ps1`,用 schtasks 注册登录时触发的隐藏窗口任务(包装 `-WindowStyle Hidden`),避免 daemon 本体闪窗。dev 场景手动终端跑即可。

### D7 断连语义:持有者不取消,等待者取消

HTTP 化引入的新失效模式,ZCode 每日 46 轮会话切换必然触发(会话切换 = POST 连接被掐断)。stdio 时代进程被杀同样中断操作,但那是平台行为;daemon 化后这是可设计项,必须显式定案:

- **硬件操作持有者不随断连取消**:flash_write 中途断连 → 操作继续跑完,结果写流失败则丢弃并落日志。半途放弃可能留下 halt/半烧状态,比多烧几秒危害大。现有工具方法不声明 CancellationToken,取消令牌不会自动传导(§3 有利条件),语义天然成立;PR-1 以代码注释钉死"不得将 RequestAborted 接入工具执行路径"防回归。
- **排队等待者随断连立即取消**:绑定 RequestAborted,断连即释放 OpGate 队列槽位,避免已死会话占位至超时(对称策略见 D2)。

### D8 配置热读:逐请求重读 ocd.json

stdio 时代每会话新进程 = ocd.json 天然每次重读;daemon 只读一次的话,`read_only`/`allow_flash_erase` 等权限改动将静默不生效。定案:**serve 模式在每个请求边界重读 ocd.json**(KB 级 JSONC,重读成本可忽略),与 stdio 语义对齐。ConfigStore 增加显式 Reload 入口,由 ServeCli 请求管道调用,工具方法不感知;操作开始时点快照生效,操作中途改配置不影响进行中的操作。

### D9 日志:stdout + 文件轮转

自启场景(schtasks + 隐藏窗口)stdout 无人看,daemon 挂了即盲排障。serve 模式日志双写(stdout + 文件),默认 `%LOCALAPPDATA%\ocdup\serve.log`,大小轮转(5MB × 3 份),不设配置键(需要时再加);前台手动终端跑同样落文件。验收含"日志落盘可查"。

### 行为变化速览(daemon 化不只是换管道,四处语义变化)

| # | 变化 | 定案 | 条款 |
|---|---|---|---|
| 1 | 客户端断连不再等于杀进程:烧录中断连 → 操作跑完、结果丢弃落日志 | 持有者不取消、等待者取消 | D7 |
| 2 | ocd.json 生效时机从"每会话新进程天然重读"变为 daemon 生命周期 | 逐请求重读,权限改动即时生效 | D8 |
| 3 | 探针占用窗口从"会话活动期"变为全天候,手动 burn 可能撞 daemon | 故障表补指引,不做跨进程互斥锁(单机单人场景) | PR-3 |
| 4 | 升级 = 全部会话共享的 daemon 重启,影响面从单会话变所有会话 | 升级指引写明恢复步骤,验收 9 实测自动恢复 | D4 |

## 6. 配置面变更

```jsonc
// ocd.json 新增(全部可选,无此块 = 不影响任何现有行为):
"serve": {
  "port": 7788,
  "host": "127.0.0.1",
  "idleExitMinutes": 0,
  "queueTimeoutSeconds": null,  // 排队等待上限;null = 取 command_timeout_seconds 同值(D2)
  "token": null,
  "allowedOrigins": [],         // 空 = 拒绝一切携带 Origin 头的请求(D5)
  "ocd_bin": null,      // 兜底;优先取环境变量 OCD_BIN
  "ocd_scripts": null   // 兜底;优先取环境变量 OCD_SCRIPTS
}
```

```jsonc
// ZCode 侧(~/.zcode/cli/config.json 的 mcp.servers.ocdup;或在 设置→MCP 页操作,
// 直接改文件必须先退出 ZCode,运行中的 App 会覆盖):
"ocdup": {
  "type": "remote",
  "url": "http://127.0.0.1:7788/mcp",
  "enabled": true
}
// 原 stdio 块的 command/args/env/cwd 全部删除(env 职责移交 daemon)
```

**回滚**:把上面块换回原 stdio 配置即可,零残留。回滚后 daemon 留着也无妨(不再被连接)。

## 7. 实施步骤(建议 PR-0 预检 + 三个 PR,合计约 3 天)

**PR-0 预检(~半天,开工门槛,结论回填本文档)**
0. hello-world Streamable HTTP(stateless)+ 假进度工具,ZCode `type: remote` 连通:直证客户端传输形态 + 实测 stateless 进度通知内联(§4 两项待验证一次消掉)。
1. 核实 `publish.cmd` 形态(自包含/框架依赖):定 ASP.NET Core 引入后的部署要求(目标机运行时/体积增量)与启动报错文案。

> **预检执行中（2026-12-07）**。预检实现入库 `tools/serve-precheck/`（独立小项目，不动主产品
> csproj；`run.cmd` 启动，回环 7788，stateless）。**服务端半边已实证**（裸 HTTP 探针，
> PR0-SERVER-OK）：单端点 `POST /mcp` 可用；stateless 无会话头依赖（notifications 独立
> POST → 202）；**progress notification 全部随 POST 响应流内联送达**（3/3 按序、先于最终
> result，SSE `data:` 行）——§4 待验证项②（stateless 进度内联）**服务端侧成立**；SDK 发送
> 机制与主产品 FlashProgress 同款（`server.SendNotificationAsync("notifications/progress", …)`）。
> 部署形态结论（步骤 1）：预检用 `Microsoft.NET.Sdk.Web`（自带 ASP.NET Core FrameworkReference）
> → serve 化后目标机需要 **ASP.NET Core 8.0.x 共享运行时**（不只基础 .NET Runtime），
> doctor 后续加该项检查（归 PR-2 步骤 7）。
> **待用户侧定案**：ZCode `type: remote` 客户端是否讲 Streamable HTTP 并把通知面给到模型
> （§4 待验证项①）——配置片段见本轮会话记录，结论回填于此。

**PR-1 传输层(核心,~1 天)**
2. csproj:`<FrameworkReference Include="Microsoft.AspNetCore.App" />` + `ModelContextProtocol.AspNetCore`(与现有 2.2.0 同线;装机时核实精确版本号)。
3. Program.cs:`serve` 子命令分发 → `ServeCli.RunAsync`(WebApplication 组装,`WithHttpTransport(o => o.Stateless = true)` + `WithToolsFromAssembly()` + `MapMcp("/mcp")`,监听 `serve.host:port`)。
4. 启动时检测 ASP.NET Core 共享框架,缺失给一句明确报错(文案取 PR-0 结论);Origin 校验中间件(D5);代码注释钉死 D7 约定:不得将 RequestAborted 接入工具执行路径。
5. `ServeCli` + 配置模型加 serve 块;HelpText 增补;stdio 路径回归测试。

**PR-2 并发与环境(~1 天)**
6. `OpGate` 工具级串行(D2):持有者记录、busy 文案、等待进度、等待者绑定断连令牌;单测兜底:扫描所有 `[McpServerTool]` 断言均过闸,防新工具漏包。
7. D8 配置逐请求重读(ConfigStore 增 Reload 入口,ServeCli 请求管道调用);环境解析 D3(env → ocd.json 兜底);doctor 增两项(daemon 健康、版本比对)。
8. `/healthz`(含 currentOp,豁免 token);单实例 bind-first 三分逻辑(D4)。
9. D9 文件日志(stdout + 轮转)。

**PR-3 运维与文档(~半天)**
10. `tools/install-serve-task.ps1`(自启注册/卸载)。
11. README:remote 注册片段、部署要求(ASP.NET Core Runtime/体积,取 PR-0 结论)、行为变化速览表;故障表补"probe busy → 查 daemon"(daemon 常驻使手动 burn 撞探针从偶发变全天候);本文档状态改"已实施";burn/verify/watch/rtt 帮助文本核对(它们不经过 daemon,注明)。
12. serve 模式纳入五门禁:单测(OpGate 串行/配置重读/单实例三分/Origin 拒绝)+ e2e(healthz、幂等、HTTP JSON-RPC 基本调用、busy 文案;mock 后端免真板)。

**插件侧(单独立项,不动本 PR)**:`ocdup-panel` 插件服务器同样指向 daemon(MCP App 面板只能调本插件清单声明的服务器,需改插件 manifest + bump 版本 + codeSMwork 台账登记)。

## 8. 验收标准

1. daemon 运行中,ZCode 反复新建/切换会话:`mcp.server.connect.started` 中 ocdup 计数 **0**(对照改造前 48/日);conhost 无 ocdup 闪窗。
2. flash_write 经 HTTP 调用,**进度通知可见**(stateless 流内联)——第一验收项。
3. 会话 A 烧录中,会话 B 调 read_memory:排队等待,收到"等待中"进度,不产生交错。
4. 切会话后回来:`connect` 不重跑探针枚举,SVD/flash 布局仍是热状态(status 可验)。
5. 双击两次 serve / 任务重复拉起:幂等退出 0;healthz 版本比对生效。
6. burn/verify/watch/rtt CLI 与 stdio 模式回归不变。
7. 断 daemon(停任务)→ ZCode 仅 ocdup 一项 disconnected,其余服务器不受牵连。
8. 烧录中断开客户端连接(模拟会话切换):操作继续跑完并落日志,目标无半烧残留(verify 回读复核);排队中断连的等待者立即释放队列槽位(D7)。
9. daemon 重启(升级)后,已连接 ZCode 会话自动恢复;若不自动,实测结论写入升级指引(D4)。
10. daemon 运行中改 ocd.json 权限(read_only):下一请求即生效,无需重启 daemon(D8)。
11. serve.log 落盘、轮转可查(D9);busy 文案含持有者 op 名与开始时间;带陌生 Origin 的请求 403,healthz 无 token 可访问(D4/D5)。

## 9. 风险与回滚

| 风险 | 应对 |
|---|---|
| ZCode remote 客户端只讲旧版 SSE,不支持 Streamable HTTP | PR-0 hello-world 直证;不通过则 blocker,暂缓合入 |
| stateless 下进度通知不达 | PR-0 预检实测;回退 `Stateless=false`(SDK 默认 2h 会话超时,可配);两者都坏则 blocker,暂停合入 |
| ASP.NET Core 引入改变部署形态(体积/目标机运行时要求) | PR-0 先核实 publish 形态;启动时共享框架检测 + 明确报错;README 部署要求同步 |
| ocd.json 是 JSONC(带注释) | 解析已存在(ConfigStore),serve 块沿用现有解析器,无新依赖 |
| net8 SDK 不含 AspNetCore 包版本匹配 | FrameworkReference 方式不换 Sdk;包版本装机时核实 |
| daemon 挂了忘了 | ZCode 显示该项 disconnected;doctor/`/healthz` + serve.log 排障;`idleExitMinutes` 与自启任务覆盖场景 |
| daemon 重启后 ZCode 不自动重连 | 验收 9 实测定案,恢复步骤写入升级指引 |
| 未来 SDK 大版本 API 变 | 传输层隔离在 ServeCli 单文件,工具层不感知 |

## 10. 范围外与后续

- **Bash 工具闪窗(416 次/日)**:App 侧 bug(#363),本方案不覆盖、也覆盖不了。
- **acccom 串口服务器**:同模式可复制,但串口并发互斥语义更敏感(双会话抢 COM 口),二期单独设计;先拿 ocdup 的实测数据说话。
- **第三方 stdio 服务器**(codegraph/findawheel/node_repl):不改源码的通用路子是 mcp-proxy/supergateway 桥接成常驻 HTTP——daemon 化收益验证后另行评估。
- **官方反馈**:落地后拿"spawn 48→0、闪窗归零、状态跨会话保持"的实测数据补充到 #1049(短期=池持久化,长期=常驻 daemon 模式,二者互补)。
