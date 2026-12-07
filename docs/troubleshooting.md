# 故障排查（Troubleshooting）

> 从**症状**出发的排障入口。此前这些知识散在 README 状态表的变更行、recipe 2 和
> KnownIssues 源码注释里，从「connect 失败」出发搜不到——本文件把它们收拢到一处。

## 0. 第一步永远是体检

```
ocdup doctor
```

[FAIL] 项自带「how to fix」；探针/后端端口 [WARN] 属正常（没插硬件 / 冷启动无后端）。
配置缺失用 `ocdup doctor --init` 生成。

## 1. 已知故障模式速查（KnownIssues，v0.4.40）

工具输出/流量日志命中下列模式时，Ocdup 会自动附「NOTE: …」行动指引（英文模式与中文
Windows 本地化报错都登记了）；这里给出人读版全表：

| 症状（报错原文，大小写不敏感） | 根因 | 行动 |
|---|---|---|
| `cannot read IDR`（常伴随 `Error connecting DP`） | 调试口没应答：目标断电、被复位按住、SWD 线没接好 | 查板子供电与 SWD 接线，重试 connect |
| `Error connecting DP` | 调试口起不来 | 查探针接线与目标供电，重试 connect |
| `connection closed by openocd` | openocd 进程掉了控制通道（目标故障后自行退出很常见） | 下一次调用会自动拉起；`backend_log` 看它最后的输出 |
| `remote host forcibly closed` / 中文系统原文 **「远程主机强迫关闭」** | 传输层被拆（后端退出或链路断） | 下一次调用自动重连；**写类操作重连后回读确认** |

## 2. 断链的「已下发未确认」语义（v0.4.40）

控制通道中断时，Ocdup 的报错是**确定性证据**而不是猜测：流量日志里有这条命令的 `cmd`
记录、没有对应 `rsp` = 命令**确实已下发到 OpenOCD、效果未确认**；只读命令会自动重连重放
一次，写类操作（写内存/寄存器、烧录、halt/reset）**不会重放**——重连后**回读定案**，
别凭感觉补一发。

## 3. 文件锁：两种成因，别混

`CS2012 / MSB3027 / "文件正由另一进程使用"` 有两种成因，解法不同：

| 成因 | 症状 | 解法 |
|---|---|---|
| **MCP 客户端在跑 ocdup** | `dotnet build` / `publish` 报 exe 被锁 | 完全退出 DSH / ZCode 再构建；或测试改走 Release 通道 `dotnet test Ocdup.sln -c Release`（`bin/Debug` 被锁时不影响 `bin/Release`） |
| **两个 dotnet 命令并发** | 同上，但**没有任何客户端在跑**——往往是 build 与 test 同时发出去 | 串行执行；或给 test 加 `--no-build` 复用上一步产物 |

**推荐姿势**（与 CI 一致）：`dotnet build Ocdup.sln && dotnet test Ocdup.sln --no-build -v q`。
在同一个 agent 会话里把 build 与 test 当两条并行工具调用一起发出去，是最容易踩第二种坑的方式。

排查顺序：先看报的是 `obj/` 里的中间产物（`ocdup.dll is being used`）还是 `bin/` 里的 exe
（`publish\ocdup.exe`）——`obj/` 基本都是并发成因，`bin/` 优先怀疑客户端。

## 4. 权限被拦（BLOCKED）

返回形如 `BLOCKED: 'flash_write' is not permitted ... See show_config.`——这是**设计行为，
不要绕过**。解除路径：

- ocd.json 里开了 `allow_set_permissions`（默认关）→ 对话式调整：`set_permissions` 运行时生效（reload/重启丢弃）；
- 否则 `show_config` 核对生效权限与来源 → 改 ocd.json 的 `permissions` 块 → `show_config reload=true` 立即生效。

## 5. 连不上 / 睡死 / 固件烧坏（救板）

整套路见 [配方 2：救板](recipes/2-recover-brick.md)：通道排障 → `connect_assert_srst`
复位态附加 → halt 现场 → 整片重烧。深睡芯片（如钥匙板 AT32F423 VBUS 掉电进 deepsleep）
必须走 `connect_assert_srst`，裸 attach 必然 `Error connecting DP`。

## 6. 后端 6666 单实例

同一时间只有一个 OpenOCD 后端；外部已开着 openocd 时 Ocdup 直接复用。多个客户端
（DSH + ZCode）共享同一后端——**不要两边同时烧录**。`disconnect` 只杀 ocdup 自己拉起的
实例（外部实例会如实说明杀不动）；目标 halted 时先 `resume` / `reset run` 再断开。

## 7. 还是不行？

- `backend_log`：ocdup 自己拉起的 openocd 近期 stdout/stderr；
- 流量镜像：`%LOCALAPPDATA%\Ocdup\mcp-traffic.jsonl`（每次工具调用的 TCL 命令/响应、
  后端生命周期事件、openocd 异步日志逐行镜像；超 2 MB 轮转）——不接 UI 直接 grep；
- 反馈issue 时附 `ocdup --version` 输出与流量日志尾部（脱敏后）。
