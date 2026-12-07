# 本机配置备忘（示例模板）

> 真实路径因机器而异，不入库（`.gitignore` 忽略 `LOCAL-MACHINE.md`）。
> 复制本文件为 `LOCAL-MACHINE.md`，把占位路径换成你的实际值——README/文档里的
> `D:/path/to/...` 都是占位符，注册客户端时从这里复制真实路径。

## Ocdup

| 项 | 本机实际值（示例） |
|---|---|
| 仓库根 | `C:\code\Ocdup` |
| 发布产物（客户端注册指向它） | `C:\code\Ocdup\publish\ocdup.exe` |
| 项目配置 | `C:\code\Ocdup\ocd.json`（`ocdup doctor --init` 生成） |
| 目标板 / 探针 | （例）AT32F403AVGT7 + CMSIS-DAP/DAPLink（`interface/cmsis-dap.cfg`） |

## OpenOCD

| 项 | 本机实际值（示例） |
|---|---|
| `OCD_BIN` | `C:\tools\openocd\bin\openocd.exe`（发行版选择见 README 支持矩阵：AT32→厂商 fork，PY32 烧录→自构建 atopenocd-py32） |
| `OCD_SCRIPTS` | `C:\tools\openocd\scripts` |

## 客户端注册位置

| 客户端 | 位置 |
|---|---|
| ZCode MCP | `~/.zcode/cli/config.json` → `mcp.servers.ocdup`（重启 ZCode 生效） |
| ZCode 插件 | 本仓库 `plugins/` 目录作为本地插件市场；插件 `ocdup-zcode` |
| DSH MCP | `~/.dsh/profiles/<web\|desktop>/cordis.patch.yml` → `mcp-ocdup` 条目（重启 DSH 生效） |

## 升级顺序（防 exe 锁）

1. 完全退出正在运行 ocdup 的 MCP 客户端（DSH / ZCode 等——常驻进程会锁住 `publish/ocdup.exe`）；
2. `dotnet publish src/Ocdup/Ocdup.csproj -c Release -o publish`（必须在仓库根执行；或根目录 `publish.cmd`，维护者门禁、自带防锁检测）；
3. `publish\ocdup.exe doctor` 冒烟后，再启动客户端。
