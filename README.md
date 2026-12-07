<div align="center">

# 🔧 Ocdup

**PC 侧的 OpenOCD 门面（MCP 服务器）**

让 MCP 客户端（DSH / ZCode / Claude Code / Cursor…）用自然语言驱动硬件调试器：
**连接探针 → 烧录固件 → 读写内存 → 执行控制**，全程无需手敲 TCL。

[![CI](https://github.com/wenliang9527/ocdup/actions/workflows/ci.yml/badge.svg)](https://github.com/wenliang9527/ocdup/actions/workflows/ci.yml)
[![设计文档](https://img.shields.io/badge/设计文档-design--plan.md-2ea44f)](docs/design-plan.md)
[![ZCode 插件](https://img.shields.io/badge/ZCode插件-ocdup--zcode-8A2BE2)](plugins/ocdup-zcode/README.md)

</div>

> **English TL;DR**: Ocdup is an MCP server that turns a hardware debug probe into the AI's
> "hands" — natural language in, OpenOCD TCL out: connect a probe, flash firmware,
> read/write memory, halt/resume, breakpoints & watchpoints. **Windows 10/11 only**;
> requires .NET 8 SDK + OpenOCD (which distribution depends on your target chip — see the
> support matrix below). Docs are Chinese; tool names, CLI output and error texts are English.
> First command on a new machine: `ocdup doctor`.

**术语表（项目内黑话首次出现先查这里）**：

| 词 | 意思 |
|---|---|
| DSH | DeepSeek Harness（一个 MCP 客户端；本项目同样支持 ZCode / Claude Code / Cursor 等任意 stdio MCP 客户端） |
| 撞机铁律 | 「烧录前 halt」——固件运行中烧录+复位会与探针抢目标；`flash_write` 默认先 halt 再编程（v0.4.39，`allow_exec=false` 降级 NOTE） |
| 钥匙板 | 仓库自带的 AT32F423 手写板（`cfgs/target_at32f423_key.cfg`；deepsleep 救板 cfg） |
| 锁芯板 | 仓库自带的 PY32F002A 手写板（`cfgs/target_py32f002a_lock.cfg` 调试 / `_flash.cfg` 烧录） |
| atopenocd-py32 | 自构建的 OpenOCD（ArteryTek fork + 移植的 `puyaf0x` PY32 烧录驱动）；PY32 烧录必需，见支持矩阵 |

---

## 💡 它能做什么

把调试器变成 AI 的「手」：你说目标，Ocdup 把它翻译成 OpenOCD 的 TCL 命令，
再把结果带上上下文整理成人话返回。典型场景：

| 你说 | AI 实际调用 | 说明 |
|---|---|---|
| 「把 build/fw.hex 烧进板子，烧完跑起来」 | `connect` → `flash_info` → `flash_write` | 自动擦写 + 校验（Verified OK）+ 复位运行 |
| 「板子里现在跑的是什么固件？」 | `verify_image` | 只读比对镜像与 flash 内容，不写任何东西 |
| 「读一下 0x20000000 处的 16 个字」 | `read_memory` | 8/16/32 位宽度；`format=json` 返回结构化值 |
| 「把整片 flash 备份下来」 | `dump_memory` | 大块落盘，返回路径 + 字节数 + sha256 |
| 「板子好像卡死了，看看现场」 | `halt` → 读写现场 → `reset run` | 执行控制；halt 后读写才可靠 |
| 「这个函数一被调用就停下来」 | `add_breakpoint` | 断点命中即停，直接看现场（v0.4.30） |
| 「这个变量一被写就停下来」 | `add_watchpoint` | 数据观察点，盯一段内存的读/写（v0.4.30） |
| 「擦掉 0x080C0000 那个扇区」 | `flash_erase_sector` | 破坏性操作，默认关闭，显式开启才可用 |
| 「跑这条 TCL：`targets`」 | `run_command` | 原始命令逃生舱，兜底专用工具没覆盖的操作 |

## 🧰 工具一览（30 个）

### 会话与诊断

| 工具 | 作用 | 权限 |
|---|---|---|
| `connect` | 连接控制通道；无监听时按 ocd.json 自动拉起 OpenOCD（`interface_cfg: "auto"` 时先识别探针）；成功后 best-effort 自动识别芯片（CPUID + DEV_ID,3s 短超时，目标不应答不拖垮连接）+ flash 布局（`flash probe`+`flash banks`，target 失配时跳过）；identify 与 `target_presets` 不符时回报 `target mismatch` 行 | — |
| `status` | 后端是否运行、版本、target 列表、通道状态（空闲时长 / 自动重连说明；只读，不启动任何东西） | — |
| `show_config` | 有效设置与每项来源（`reload=true` 重读 ocd.json） | — |
| `backend_log` | ocdup 自己拉起的 openocd 近期 stdout/stderr（异步 `Info:` / `Error:` 日志从这里出） | 只读 |
| `identify_chip` | **连上后确认芯片**：读 CPUID（0xE000ED00，ARM 内核标准）+ 厂商 ID 寄存器（默认 0xE0042000），DEV_ID 按 ocd.json 的 `chip_id_map` 给出家族；家族与当前 `target_cfg` 不符时附失配行 | 只读 |
| `set_target` | **换芯片不重启会话**：按 ocd.json 的 `target_presets` 注册表切 target_cfg 并重启后端（target 是启动参数，必须重启；只重启 ocdup 自拉的实例；起不来自动回滚） | `read_only` |
| `set_permissions` | **运行时改权限**（免改 ocd.json；闸 = ocd.json 的 `allow_set_permissions`，默认关；reload/重启丢弃） | 自身的授权闸 |

### 烧录

| 工具 | 作用 | 权限 |
|---|---|---|
| `flash_info` | 列出 flash banks（驱动、基址、大小） | 只读 |
| `flash_write` | **下载**：烧录镜像（**默认先 halt 再编程**，v0.4.39——固件在写相静止，`allow_exec=false` 降级 NOTE；写 → 独立读回校验判据 → 可选复位运行；结论四态：verified / verify FAILED / write failed / verify INCONCLUSIVE——CRC 算法没跑起来，**不是固件不匹配**，v0.4.30 起与 verify_image 同一份判据）；执行期 openocd 日志行以 progress notification 推回带 progressToken 的调用方；**末行机器可读结论** `OCDUP-RESULT: flash-write=<OK\|VERIFY-FAILED\|WRITE-FAILED\|INCONCLUSIVE\|UNVERIFIED>`（v0.4.34） | `read_only` / `allow_flash` / 白名单 / 上限 |
| `verify_image` | **烧后独立校验**：镜像与目标 flash 比对，不写任何东西（回答「板子里到底是谁」）。后端 CRC 算法需目标静止，固件在跑时可能报 `VERIFY INCONCLUSIVE`（**不代表固件不匹配**，halt 后重试）；末行 `OCDUP-RESULT: verify=<OK\|FAILED\|INCONCLUSIVE>`（v0.4.34） | 只读 |
| `flash_erase_sector` | 擦除 flash 扇区（破坏性，默认关闭） | `read_only` / **`allow_flash_erase`（默认 false）** |

### 内存读写

| 工具 | 作用 | 权限 |
|---|---|---|
| `read_memory` | **读指定地址**：按 8/16/32 位宽度读回；`format=json` 返回结构化值（免解析 OpenOCD 文本）；宽读失败自动降级逐字节重试一次（v0.4.39，输出带 fallback 标注） | 只读 + 体积上限 |
| `dump_memory` | **大块读落盘**：整片 flash / RAM 快照存成文件，返回 sha256 + 前 64 字节；末行 `OCDUP-RESULT: dump=<OK\|PARTIAL>`（PARTIAL = 后端输出带错、文件已落但内容存疑，v0.4.34） | 目标侧只读；PC 侧落盘受 `dump_allowed_paths`（默认 `dumps/`）+ `dump_max_bytes`（默认 64 MB）约束 |
| `write_memory` | 写内存/寄存器（一条命令写多个值）；`verify=true` 写后回读比对（v0.4.39——写命令被接受 ≠ 值进去了，不一致 ERROR 带地址/期望/实际） | `read_only` / `allow_memory_write` |

### 执行控制与逃生舱

| 工具 | 作用 | 权限 |
|---|---|---|
| `halt` / `resume` / `reset` | 执行控制：halt 后读写才可靠，并带回核心寄存器现场（pc/lr/sp/xpsr，「跑飞在哪」一步定位）；reset run 重启固件 | `read_only` / **`allow_exec`（默认 true）** |
| `add_breakpoint` / `remove_breakpoint` / `list_breakpoints` | **断点**（M-bp，v0.4.30）：按地址设/删（remove 不带地址 = 全清；length 恒下发，默认 2 = Thumb 指令宽；hw=true 硬件断点），命中即停；list 纯读无闸。**真机核定（2026-10-19）**：软断点需目标 halted（运行态设会回 `can't add breakpoint: target running`），硬件断点运行态可设 | `read_only` / **`allow_exec`** |
| `add_watchpoint` / `remove_watchpoint` | **数据观察点**（M-bp，v0.4.30）：盯一段内存的读/写/读写（access r/w/a），命中即停；remove 不带地址 = 全清（后端无统一 all 形态，走「列出逐个删」）。**真机核定**：需目标 halted；数量受芯片硬件限制 | `read_only` / **`allow_exec`** |
| `run_command` | 原始 TCL 逃生舱（单行命令，兜底专用工具没覆盖的操作）；写类命令带内容分类（RawCommandPolicy）：`program`/`dump_image`/`shutdown` 等重定向专用工具，`erase`/`fill`/`mww`/`reset`/`bp`/`wp` 等走对应专用闸 | `read_only` / `allow_raw_command`（默认 false） |
| `disconnect` | 断开 ocdup 自拉的后端并释放探针（让给别的 agent 软件；幂等；端口上是外部实例时杀不动会如实说明）；目标 halted 时结论附提示——后端停了没人 resume，要保持运行先 `resume` / `reset run` 再断开 | `read_only`（后端生命周期，**不进 `allow_exec`**） |

### 符号层（L1，按变量名读写）

| 工具 | 作用 | 权限 |
|---|---|---|
| `list_variables` | 列出 .elf 里的变量（地址/大小/名，可 pattern 过滤）——PC 侧读文件，不动目标 | — |
| `read_variable` | 按名读变量（ELF 定位 → 目标读回；受 `memory_read_max_bytes` 约束） | 只读 |
| `write_variable` | 按名写 1/2/4 字节变量（大对象走 `write_memory`） | `read_only` / `allow_memory_write` |

> 用法：`ocd.json` 里把 `elf_path` 指到编译产物（未 strip 的 .elf），三个工具就都有默认镜像了。

### 符号层（L2，按名读写外设寄存器，v0.4.21）

| 工具 | 作用 | 权限 |
|---|---|---|
| `load_svd` | 加载 CMSIS-SVD 文件（自研 XML 解析，支持 cluster 展平与三种位域写法），列外设/寄存器清单——PC 侧读文件，不动目标 | — |
| `read_peripheral_register` | **按名读寄存器**（`"RCC.CR"`、簇寄存器 `"TIM1.PWM.CCR"`）：地址从 SVD 解出，读回带位域解码 + reset 比对；`svd_path` 可作默认镜像 | 只读 |
| `write_peripheral_register` | 按名写寄存器：值按寄存器宽度掩码；SVD access 为 read-only 的寄存器即使权限放行也拒写 | `read_only` / `allow_memory_write` |

### ⏱ watch CLI（M-watch，v0.4.3）

盯变量曲线/调参用**子命令 CLI**（长时运行不占 MCP 串行通道），配置与后端复用 `ocd.json`：

```bash
ocdup watch --name gCounter --name flag          # 默认 250ms 一拍,人读格式,Ctrl+C 结束
ocdup watch --name gCounter --format csv --interval 100 > log.csv   # 重定向画曲线(csv 形态 stdout 只出表头+数据行)
ocdup watch --name adc --halt                    # 每拍暂停固件读一致快照(过 allow_exec 闸)
ocdup watch --help                               # 全部选项
```

退出码对齐 burn/verify/rtt 家族：`0` 正常结束（含 Ctrl+C）、`2` 用法/配置/权限（BLOCKED）、
`3` 后端或控制通道丢失（连续 30 拍失败）。

### 🩺 doctor CLI（P1-6，v0.4.15；--init 与探针 WARN 为 v0.4.43）

换机 / 上手排障第一步——把外部依赖拼成一张 [OK]/[WARN]/[FAIL] + 如何修的体检单
（只读：不拉起 openocd、不碰目标；端口已有监听时只做一次只读 version 查询；有 FAIL 退出码 1，
用法错退出码 2，可进 CI）：

```bash
ocdup doctor            # 检查 ocd.json / OCD_BIN(--version 实跑) / OCD_SCRIPTS / 探针 / 后端端口
ocdup doctor --init     # 自动生成最小安全集 ocd.json（绝不覆盖已有；binary/scripts 就绪才能生成）
```

探针没插只报 [WARN]（纯软件环境也能拿 exit 0 绿灯）——「环境坏了」和「只是没插硬件」
从此可区分；`--init` 生成的文件自带说明注释，首次 connect 后按 identify_chip 输出把
DEV_ID 回填进 `chip_id_map`（一行）即解锁自动认芯。

### 📡 rtt CLI（SEGGER RTT 实时读取，v0.4.19）

读固件 printf / 自定义日志流**子命令 CLI**（同 watch：长时连续流不占 MCP 串行通道）。
命令面按本机 atopenocd-py32 实测定案（fork 无 `rtt terminal`，数据走 `rtt server` 的本机 TCP 端口）；
原始字节直通 stdout（二进制协议安全），进度与结论走 stderr：

```bash
ocdup rtt                                        # 默认:channel 0,控制块搜索 0x20000000+4096,Ctrl+C 结束
ocdup rtt --address 0x20000400 --lines 1000 > rtt.log   # 精确控制块地址(查 map 文件 _SEGGER_RTT),收满 1000 行停
ocdup rtt --info                                 # 只列控制块通道清单,不开数据流
ocdup rtt --channel 1 --seconds 30               # 换通道,30s 自动收尾
```

> 控制块没找到时先查固件 map 文件的 `_SEGGER_RTT` 符号地址，`--address` 精确指过去。

## 📖 常用配方（recipes）

| 配方 | 场景 |
|---|---|
| [新板首次烧录闭环](docs/recipes/1-first-flash.md) | 插上陌生板子：预检 → connect 认芯片 → 失配切 cfg → 烧录 → 读回验证 |
| [救板](docs/recipes/2-recover-brick.md) | 连不上/睡死/固件烧坏：通道排障 → connect_assert_srst → halt 现场 → 整片重烧 |
| [观测运行中的固件](docs/recipes/3-observe-running.md) | watch 变量曲线 / rtt printf 日志流 / halt 卡死现场，三者怎么选 |
| [量产治具烧录](docs/recipes/4-production-burn.md) | `ocdup burn` + doctor 预检 + exit code 分流的治具脚本骨架 |

### 🔥 burn CLI（量产烧录，v0.4.20）

治具/产线/CI 的非交互烧录——与 `flash_write` 工具**同一编排核心**（权限闸 + program →
独立读回校验 → reset 门控），按退出码分流：

```bash
ocdup burn --file build/fw.bin --address 0x08000000   # 写入+读回校验+reset run
ocdup burn --file build/fw.elf --no-reset             # 治具自己断电上电,跳过 reset
echo $?    # 0=verified  1=读回不符/写失败/INCONCLUSIVE  2=用法/配置/权限(BLOCKED)  3=后端故障
```

> 烧录中刻意不响应 Ctrl+C：写相中断 = 半截固件；要中止请直接断探针。

### ✅ verify CLI（只读比对，v0.4.26）

烧后复核/金板抽检，不进 MCP 会话——与 `verify_image` 工具**同一判据**（无
"verified N bytes" 确认即不通过），只读不动目标：

```bash
ocdup verify --file build/fw.bin --address 0x08000000
echo $?    # 0=verified  1=VERIFY FAILED  2=用法/配置  3=后端故障
```

> 后续里程碑：L3 协议字典 / 多后端注册表（Q8 方案已定案）/ provisioning / 条件断点
> （断点与观察点基础能力 v0.4.30 已落地），见[设计文档第 12/16 节](docs/design-plan.md)。

## 🏗️ 架构

```mermaid
graph LR
    subgraph PC
        A["MCP 客户端<br/>DSH · ZCode · Claude Code · Cursor"] -->|"stdio"| B["Ocdup<br/>MCP 服务器（.NET 8）"]
        B -->|"TCL-RPC · 127.0.0.1:6666"| C["OpenOCD"]
        B -.->|"前置检查"| P["PermissionGate<br/>权限闸"]
        B -.->|"分层合并"| K["ocd.json<br/>项目配置"]
    end
    C -->|"USB"| D["探针<br/>AT-Link · CMSIS-DAP/DAPLink · ST-Link · J-Link"]
    D -->|"SWD / JTAG"| E["目标 MCU<br/>AT32F403A 等"]
```

分层职责：**接入层**（MCP SDK，不含硬件逻辑）→ **工具层**（one tool = one capability）→
**控制层**（TCL-RPC 客户端 + 子进程生命周期）／**权限层**（变更类操作前置检查）／**配置层**（分层合并 + 来源追踪）。
设计细节见 [docs/design-plan.md](docs/design-plan.md)。

## 🚀 快速开始

### 1. 前置条件

> **平台**：当前仅支持 **Windows 10/11**——探针枚举（USB PnP）、后端进程托管（Win32 Job）、
> 发布脚本（publish.cmd）都依赖 Windows；Linux/macOS 未验证。

- **.NET 8 SDK**（构建与运行 Ocdup）
- **OpenOCD**（提供探针驱动与 target 脚本），二选一：
  - `OCD_BIN` 指向 openocd 可执行文件、`OCD_SCRIPTS` 指向 scripts 目录；
  - 或把 openocd 放进 PATH。
  - **用哪个发行版取决于目标芯片**（装错了要到第一次 connect 才爆，见下方支持矩阵）。
- **探针**（可选，纯软件体验可不插）：`ocd.json` 的 `interface_cfg` 设 `"auto"` 时，连接阶段
  自动识别已插探针（AT-Link / CMSIS-DAP / ST-Link / J-Link，带 60s 进程内缓存）；也可显式写脚本名。
- **Python 3.x**（仅开发/跑 e2e 需要，普通使用不需要）

**OpenOCD 支持矩阵**：

| 目标芯片家族 | 需要的 OpenOCD 发行版 | 是否随本项目分发 |
|---|---|---|
| STM32 等官方支持家族 | 官方 OpenOCD 发行版（含 xPack 打包）即可 | 否（自行安装） |
| AT32（雅特力） | ArteryTek 官方 openocd fork——`target/at32f403axx.cfg` 等 AT32 脚本是 fork 专属，官方发行版没有 | 否（随厂商 SDK/官网获取） |
| PY32（普冉）**烧录** | 须**自构建** atopenocd-py32（`puyaf0x` 烧录驱动是移植的，任何发行版都没有），构建指引见 [docs/openocd-puya-build.md](docs/openocd-puya-build.md)，约半天 | 否（无预编译产物） |
| PY32 **调试观察**（halt/读内存/dump，不烧录） | 官方 OpenOCD 即可（`cfgs/target_py32f002a_lock.cfg` 不挂 flash 驱动） | — |

环境装完先跑 `ocdup doctor` 体检一遍（见下方 doctor CLI）——哪项 ❌ 会直接给「如何修」；
配置还没建的话 `ocdup doctor --init` 直接生成一份最小安全集的 ocd.json。

### 2. 构建

```bash
dotnet build Ocdup.sln
```

此时还没有 `ocdup` 命令可用——doctor 等 CLI 用 `dotnet run --project src/Ocdup -- doctor` 调起，
或先做第 4 步发布再用 `publish\ocdup.exe`。

### 3. 配置

推荐 `dotnet run --project src/Ocdup -- doctor --init` 自动生成一份最小安全集
（自带说明注释、绝不覆盖已有文件）；也可复制 `ocd.json.example` 为 `ocd.json` 手工改
（或用 `OCD_CONFIG` 指向任意位置）。
多芯片场景（v0.4.0）：`target_presets` 注册表（家族名 → openocd target cfg）+
`chip_id_map`（DEV_ID → 家族名）——identify 认出板子与当前 `target_cfg` 不符时
回报失配行，`set_target <家族名>` 一键切换并重启后端，换板子不用改文件、不用重启
会话。权限按需收紧（见[权限与安全](#-权限与安全)）；
联调期把 `elf_path` 指到编译产物 .elf，即可按变量名读写（符号层 L1）。

**板级 cfg（[cfgs/](cfgs/)）**：仓库自带两块手写板的专用 target cfg（`target_presets`
用绝对路径指向它们），cfg 头部注释即排障记录：

- `cfgs/target_at32f423_key.cfg` — 钥匙板（AT32F423TCU7）。固件在 VBUS 掉电时进
  deepsleep（深睡禁调试、AHB-AP 全堵），裸 attach 必然 `Error connecting DP`；cfg 用
  `reset_config srst_only srst_nogate connect_assert_srst` 在复位态完成附加。注意
  `connect_assert_srst` 本身不含 SRST 存在位——缺 `srst_only` 时 openocd 报
  `BUG: can't assert SRST`、复位拉不住，深睡芯片救不活（2026-10-07 实测踩到）。
- `cfgs/target_py32f002a_lock.cfg` — 锁芯板（PY32F002A，Cortex-M0+）调试 cfg：
  最小通用 cortex_m 目标（不挂 flash 驱动），供 halt / 读内存 / dump_memory /
  符号读写等调试观察。
- `cfgs/target_py32f002a_flash.cfg` — 锁芯板烧录 cfg：多一行 `flash bank` 挂
  **puyaf0x** 驱动——该驱动已移植进**自构建**的 atopenocd-py32 二进制（不随仓库分发，
  构建全程见 [docs/openocd-puya-build.md](docs/openocd-puya-build.md)，v0.4.4；PY32 烧录
  必须用它，见上方支持矩阵）。量产产线仍走 J-Link + prod_burn.py，开发烧录已可在 ocdup 内闭环。

### 4. 发布（客户端注册的前提——客户端要指的就是这份产物）

```bash
dotnet publish src/Ocdup/Ocdup.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded -o publish   # 单文件产物（整个发布就 1 个文件）；必须在仓库根执行
publish\ocdup.exe doctor   # 冒烟：这份产物在发布机上体检一遍
```

> `publish/` 不入库（gitignore），clone 后不存在——这就是为什么先发布再注册。
> 根目录的 `publish.cmd` 是**维护者发布门禁**（强制干净工作树 + 全量单测 + 防锁检测），
> 日常使用走上面两行就够。

## 📱 客户端注册

> 路径说明：本文所有 `D:/path/to/...` 均为**占位符**，按本机实际位置替换
> （本机真实路径记录在 `LOCAL-MACHINE.md`，该文件已 gitignore、不入库）。

任何支持 stdio MCP 的客户端都可以注册：

```json
{
  "mcpServers": {
    "ocdup": {
      "command": "D:/path/to/Ocdup/publish/ocdup.exe",
      "args": [],
      "env": {
        "OCD_CONFIG": "D:/path/to/Ocdup/ocd.json",
        "OCD_BIN": "D:/path/to/openocd/bin/openocd.exe",
        "OCD_SCRIPTS": "D:/path/to/openocd/scripts"
      }
    }
  }
}
```

> `OCD_CONFIG` 省略时，Ocdup 按客户端进程的 CWD 找 `ocd.json`。

**通用纪律（所有客户端都适用）**：

- 注册一律指向 `publish/` 产物，**别指向 `bin/Debug`**——客户端是常驻进程，
  会锁住正在运行的 exe，导致开发时 `dotnet build` 报「文件被 ocdup 锁定」。
- **发布/升级顺序**：完全退出客户端 → 跑根目录的 `publish.cmd`（防锁检测 + 全量单测 +
  单文件发布）或「4. 发布」的单文件命令行 → 再启动客户端。
- **6666 端口单实例**：同一时间只能有一个 OpenOCD 后端；外部已开着 openocd 时
  Ocdup 直接复用。多个客户端（如 DSH + ZCode）共享同一后端，**不要两边同时烧录**。

<details>
<summary><b>在 DSH 中注册</b>（cordis.patch.yml）</summary>

往 `~/.dsh/profiles/<web|desktop>/cordis.patch.yml` 追加一个
`@deepseek-ai/dsh-mcp-client` 插件条目，完全退出并重启 DSH 后，工具以
`mcp__ocdup__<tool>` 出现在所有会话：

```yaml
- insert:
    - id: mcp-ocdup
      name: '@deepseek-ai/dsh-mcp-client'
      config:
        serverName: ocdup
        transport: stdio
        command: D:/path/to/Ocdup/publish/ocdup.exe
        args: []
        env:                       # DSH 不透传宿主 env，路径要显式给
          OCD_CONFIG: D:/path/to/Ocdup/ocd.json
          OCD_BIN: D:/path/to/openocd/bin/openocd.exe
          OCD_SCRIPTS: D:/path/to/openocd/scripts
```

> 卸载：删除该 insert 块并重启 DSH。

</details>

<details>
<summary><b>在 ZCode 中注册</b>（config.json + 可选插件）</summary>

编辑 `~/.zcode/cli/config.json`，在 `mcp.servers` 里加入：

```json
"ocdup": {
  "enabled": true,
  "command": "D:\\path\\to\\Ocdup\\publish\\ocdup.exe",
  "args": [],
  "env": {
    "OCD_CONFIG": "D:\\path\\to\\Ocdup\\ocd.json",
    "OCD_BIN": "D:\\path\\to\\openocd\\bin\\openocd.exe",
    "OCD_SCRIPTS": "D:\\path\\to\\openocd\\scripts"
  },
  "type": "stdio"
}
```

完全退出并重启 ZCode 后，工具以 `mcp__ocdup__<tool>` 出现在所有会话。

仓库还带 ZCode 插件 `plugins/ocdup-zcode`（ocdup-flash skill +
`/ocdup-status`、`/ocdup-flash`、`/flash-verify` 命令，纯知识层、不含 MCP server）：在 ZCode →
Settings → Plugin Management → Discover → `+` 添加本仓库的 `plugins/` 目录并
安装即可，详见 [plugins/ocdup-zcode/README.md](plugins/ocdup-zcode/README.md)。

</details>

## 📖 使用示例

注册好之后，直接用自然语言下指令即可（AI 会自动选工具与参数）。等价的手动工具序列：

**烧录 → 校验 → 复位运行 → 读向量表**

```text
connect
flash_info
flash_write file=build/fw.bin address=0x08000000    # .elf/.hex 不需要 address
read_memory address=0x08000000 count=16 width=32 format=json
```

**整片 flash 快照**（绕开 read_memory 的 4KB 文本上限）

```text
connect
dump_memory file=dumps/flash.bin address=0x08000000 length=1048576
```

**卡死排查**

```text
halt
read_memory ...        # 看现场
resume                 # 或 reset run 重启固件
```

**烧后独立校验**（不写任何东西）

```text
verify_image file=build/fw.bin
```

**权限被拦时**：返回形如 `BLOCKED: 'flash_write' is not permitted ... See show_config.`——
若 ocd.json 里开了 `allow_set_permissions`，直接对话式调整（`set_permissions` 运行时生效，
reload/重启丢弃）；否则 `show_config` 核对生效权限，改 ocd.json 的 `permissions` 块并
`show_config reload=true`。拦截是设计行为，不要绕过。

## 🔒 权限与安全

| 权限项 | 默认 | 闸住的操作 |
|---|---|---|
| `read_only` | false | 总闸：以下全部（含 `set_target` 的后端重启） |
| `allow_flash` | true | `flash_write` |
| `allow_memory_write` | true | `write_memory` |
| `allow_flash_erase` | **false** | `flash_erase_sector`（破坏性，显式开启） |
| `allow_exec` | true | `halt` / `resume` / `reset` + 断点/观察点五件（`disconnect` 不在此列——后端生命周期只过 `read_only`） |
| `allow_raw_command` | **false** | `run_command`（v0.4.12 起默认收紧；开启后写类命令仍有内容分类——同权或重定向专用工具） |
| `allow_set_permissions` | **false** | `set_permissions`（运行时改权限）——人类授权开关：放宽权限的决定权在人 |
| `flash_allowed_paths` | []（不限） | 烧录文件必须在白名单目录内 |
| `flash_max_bytes` | 0（不限） | 超大烧录文件拒绝 |
| `dump_allowed_paths` | `dumps/` | dump 落盘目标白名单 |
| `dump_max_bytes` | 64 MB | dump 大小上限（0 = 不限） |
| `memory_read_max_bytes` | 4096 | 单次读回体积上限（防呆） |

所有设置写进 `ocd.json` 的 `permissions` 块（或顶层平铺同名字段），改完
`show_config reload=true` 立即生效；`show_config` 同时显示每项的来源。

## 🧪 开发与测试

```bash
dotnet test Ocdup.sln                     # 482 个单测，不需要硬件
ocdup --version                            # 版本自报（治具脚本/排障用；--help 看子命令总览）
python tools/e2e_fake_backend.py          # 端到端：假 TCL-RPC 后端 + 真实 MCP 会话
```

- `tools/e2e_fake_backend.py` 启动一个假 TCL-RPC 后端（模拟 6666 端口）与真实
  MCP stdio 会话，覆盖工具注册、烧录/读内存/落盘链路、权限拦截文案、后端启动
  失败诊断——**没有硬件也能回归**。可用 `OCDUP_DLL=<path>` 指向任意构建产物。
- **流量镜像**：每次工具调用的 TCL 命令/响应、后端生命周期事件追加到
  `%LOCALAPPDATA%\Ocdup\mcp-traffic.jsonl`（超 2 MB 轮转）；openocd 自己的
  异步日志（`Info:`/`Error:`/target 事件）也逐行镜像（`direction: "log"`）。
  不接 UI 就能排障（直接 grep）。
- **DSH 侧边栏面板**：[tools/dsh-ocdup-panel/](tools/dsh-ocdup-panel/)
  （`deploy.cmd web` 部署 + 重启 DSH），右侧停靠栏实时显示命令/响应/日志/后端
  事件，五向过滤、目标过滤、正则搜索、导出 JSONL。**v1.2.0**：调用配对视图
  （cmd↔rsp 成行、log 归入调用）、烧录进度条（擦除/写入/校验分段）、会话分组、
  工具 chips 快捷过滤、关键行高亮、键盘导航 ↑/↓/Enter；**v1.2.1**：链路状态区
  （探针/芯片/Flash 布局常驻工具栏，点击定位来源）；**v1.2.2**：connect 自动识芯后
  芯片段自动填充，缺段给「复制提问」占位；**v1.2.3**：工具栏/链路行整体美化（统一
  28px 控件、状态胶囊、小卡片），链路三段说人话——探针显示烧录器类型（CMSIS-DAP /
  J-Link / ST-Link 而非 .cfg 文件名）、芯片只信实测（`chip_id_map` 命中才显示型号，
  否则内核 + dev + 「型号未识别」，cfg 文件名推定不上卡）、Flash 只写容量（1024 KB）；
  **v1.2.4**：「台架仪器」界面改版（工具栏两行化、链路「规格读数条」、列表 sticky
  列头条、控件统一 28px/6px 圆角 + tabular 数字）；**v1.2.5**：链路三段语义色
  （探针蓝 / 芯片绿 / Flash 琥珀，与流水方向色同一套语言）；**v1.3.0**：配套 v0.4.0
  的 target 注册表——链路行出现「⚡ 切换 <家族名>」胶囊（identify 发现板子与
  target_cfg 不符时，点击复制 `mcp__ocdup__set_target` 调用）；**v1.3.1**：Flash 段报 bank 合计（双 bank 一片多大一眼可见）、工具栏下排分组、stats 方向色图例、调用视图列头条、链路卡左色条；
  **v1.3.2**：界面精修（按钮/文字/配色）——控件不折行、engaged 态统一墨色实底（不再撞宿主品牌色）、
  方向过滤改「通道 chip」、工具条单行横滚、链路读数条值/段名层级翻转、搜索框内嵌正则开关；**v1.3.3**：修「侧栏图标点了没反应」（注册契约对齐宿主 0.2.0-rc.2：侧栏行自己绑 `selectPanel(id)`，只认 main 里同一个 id，旧版 body 注册在右栏槽 → 缺 key 抛错 → 静默）；**v1.3.4**：入口回右栏 guide 卡（左侧图标移除）+ 链路行第四段「后端」断开/恢复开关（`POST /api/ocdup-backend` → Host `ctx.tools.execute` → `mcp__ocdup__disconnect`，探针让给别的 agent 软件；MCP 门面不断，connect 即恢复）；**v1.3.5**：后端段结论压缩成一个词（完整文案进 tooltip/流水）、「后端」调到段首、链路行窄停靠换 2×2 网格；**v1.3.6**：轮转的历史不再从面板上消失——Host 尾随判定「活动文件收缩且 .1 刚换过」即 ocdup 轮转（非清空），自动把 .1 尾部窗口接进内存环（正在看的面板不白屏），空态给出 .1 大小/时间 + 「加载 .1 尾部」按钮（`POST /api/ocdup-log/rotated`，同一份不重复灌入）；**v1.3.7**：空态也要能控后端——链路行常驻，没流量时也有「后端」断开/恢复卡（单卡在窄停靠满整行），顺带修掉「清空后加载备注还说已加载 N 条」和「清空后同一份 .1 不能再加载」两个自家 bug；**v1.3.8**：失配胶囊从「复制 set_target 命令」升级为一键直调（点击 → `POST /api/ocdup-target` → Host `ctx.tools.execute` → `mcp__ocdup__set_target`，切换=重启后端；成功后自动 connect 刷新链路行，烧录进行中需二次确认）——用户实测 403 板插着而 cfg 钉在 423 钥匙板上，connect 每次崩 openocd（DEV_ID 读 0 → flash probe 断言 abort），表现为「连上就自己断开」；**v1.3.9**：轮询链自愈——fetch 加 10s AbortController 超时（挂起的请求曾把整条链永久楔住：`inFlightRef` 永远 true，连切标签的立即刷新都被挡死，用户实测视图冻死 3 分钟）+ kick 机制（切回本标签/窗口聚焦/visibilitychange 立即补一拍）；**v1.4.0**：全项目复查面板侧修三个 P1（默认流水视图没有烧录进度条/烧录中保护——flashCall 两种视图都从配对结果取；后端卡片在启动失败/心跳丢失后显示陈旧「已连接」——失败 SYS 行归一 stopped、外部实例 still running 归 running；轮转漏救两侧丢行——判定升级为「.1 换了 + 活动文件 mtime 被重写」，信号选型避开 NTFS 隧道效应下的 birthtime）+ 八个边角（探针段不解析失败文案 / kick 定时器泄漏 / 两个 POST 加客户端超时 / 匹配主题与显示同截断 / 芯片卡 dev 回退 / gap 行服从 port 过滤 / null 行不吞后续批 / Host 入口类型归一）。零依赖行为测试
  `node test.js`（v1.5.2 起无参默认跑全四套件；`node test.js core|window|api|client` 可单跑，250 项断言）；改代码只改真源目录再 `deploy.cmd`。
- **发布**：根目录 `publish.cmd`（单测 Release → publish → 提示重启 DSH；检测到
  ocdup.exe 在跑会拒绝执行）。CI：`.github/workflows/ci.yml`（build + 单测 + e2e +
  工具描述字节预算门禁 `measure_tools.py --budget 25500`，v0.4.33 起）。

### 🔒 文件锁：两种成因，别混

`CS2012 / MSB3027 / "文件正由另一进程使用"` 有两种成因，解法不同：

| 成因 | 症状 | 解法 |
|---|---|---|
| **MCP 客户端在跑 ocdup** | `dotnet build` / `publish` 报 exe 被锁 | 完全退出 DSH / ZCode 再构建；或测试改走 Release 通道 `dotnet test Ocdup.sln -c Release`（`bin/Debug` 被锁时不影响 `bin/Release`） |
| **两个 dotnet 命令并发** | 同上，但**没有任何客户端在跑**——往往是 build 与 test 同时发出去 | 串行执行；或给 test 加 `--no-build` 复用上一步产物 |

**推荐姿势**（与 CI 一致）：

```bash
dotnet build Ocdup.sln && dotnet test Ocdup.sln --no-build -v q
```

`&&` 保证串行，`--no-build` 让 test 直接用 build 产物、连编译都省掉。
在同一个 agent 会话里把 build 与 test 当成两条并行工具调用一起发出去，是最容易踩第二种坑的方式。

> 排查顺序：先看报的是 `obj/` 里的中间产物（`ocdup.dll is being used`）还是
> `bin/` 里的 exe（`publish\ocdup.exe`）——`obj/` 基本都是并发成因，`bin/` 优先怀疑客户端。

更多从**症状**出发的排障入口（KnownIssues 故障模式速查、断链「已下发未确认」语义、
权限拦截解除、救板指引）收拢在 [docs/troubleshooting.md](docs/troubleshooting.md)。

## 📍 项目状态

| 里程碑 | 状态 |
|---|---|
| S1 骨架 / S2 控制层 / S3 烧录与读内存 | ✅ 482 个单测 + 假后端 e2e 覆盖（55 个检查段，全段带断言） |
| S4 真机联调 | ✅ AT32F403AVGT7 + CMSIS-DAP v2（DAPLink `0D28:0204`）+ atopenocd：`connect` → `flash_info` → `flash_write`（擦 25 扇区、写 + Verified OK、reset run）→ `read_memory` 运行态读回向量表。**2026-10-13 第二轮**：`burn`/`verify` 治具链路 dump → burn → verify → dump 闭环 sha256 一致；实烧 SL150 v4.0 固件（74.4KB）后 hex 覆盖区逐字节零差异、固件正常运行 |
| 安全与正确性加固（v0.4.12–v0.4.16） | ✅ `run_command` 内容分类（写类命令与专用工具同权/重定向）、`flash_write` 以独立读回校验为权威判据、断链只读自动重放 + 空闲心跳、烧录/擦除/dump 执行期 progress notification |
| doctor CLI | ✅ `ocdup doctor` 五项环境体检（ocd.json / OCD_BIN / scripts / 探针 / 后端端口），换机第一步 |
| 全项目优化轮（v0.4.30） | ✅ burn/flash_write 的读回判据与 verify_image 对齐（CRC 起不来 = INCONCLUSIVE，不再误报不匹配）；watch csv 形态人读信息改走 stderr（重定向得干净 CSV）；raw 通道补断点/观察点分类（bp/wp 归 allow_exec）；ELF 符号解析加 mtime 缓存 + dump 哈希/预览单趟读；**M-bp 断点/观察点五件落地**（30 工具；2026-10-19 真机核定：length 恒下发、运行态仅硬件断点可设、观察点全清走「列出逐个删」）；`ocdup --version`/`--help` |
| 第三轮复查（v0.4.31–v0.4.32，docs/audit-2026-10-24.md） | ✅ watch --halt Ctrl+C 窗口收尾 resume 必达（不再残留 halted）+ watch 退出码对齐家族；bp 五件 op 各归其名（list_breakpoints 断链重放生效）；read/write_variable 非对齐地址修复；SVD 数组寄存器 `[%s]` 按名可达 + svd_path 损坏时报真因；BackendSession 定向失效（不再误杀并发新连接）；工具描述瘦身 25,963→24,900 B（契约逐条保留） |
| 第四轮批次A（v0.4.33，docs/round4-plan.md） | ✅ TryParseHex 拒带符号 hex；launcher host/transport 进 TCL 前转义（配置侧注入面收口）；ConfigStore 读-改-写单锁（并发 set_permissions/set_target 不丢更新）；doctor 探测进程补 Dispose；插件面板版本单一源（PROXY_VERSION 派生自 package.json，0.1.0→0.3.0）；插件 0.4.7（携带第三轮 SKILL.md 变更，原生 CLI 更新可达）；DSH 面板 test.js 无参跑全四套件（v1.5.2）；e2e 补非对齐 read/write_variable 场景；CI 第五道门禁：工具描述字节预算 `--budget 25500` |
| 第四轮批次B（v0.4.34，A-10 契约变更） | ✅ flash_write / verify_image / dump_memory 输出**末行机器可读结论** `OCDUP-RESULT: <op>=<verdict>`（flash-write 五态 / verify 三态 / dump OK·PARTIAL；人读文本一字不动，早退 ERROR/BLOCKED 不带此行，CLI 仍走退出码族）；描述瘦身二期：删参数回顾句 + 参数级压缩，24,900→**24,570 B**；e2e 钉死全部七种标记形态；插件 0.4.8（SKILL.md 同步标记语法） |
| 串帧修复（94fc133，v0.4.34 后续） | ✅ TCL-RPC「半次往返毒化连接」修复：取消/超时后迟到的应答被定向作废，不再错位传染（现象「读什么都返回同一条旧值」）；单测 408→424 |
| DSH 面板 v1.5.3 | ✅ 读 `OCDUP-RESULT` 机器结论行上色/判红 + 修「烧失败画绿✓」；断言 234→**250**（client 169→185） |
| 第五轮快赢批（v0.4.35，docs/audit-2026-11-01.md） | ✅ raw 通道封堵 `[...]` 命令替换绕过（含 `[` 段一律 BLOCKED——替换先于头命令求值，曾可从参数里走私 BLOCKED 清单命令，F-1）；flash_erase_sector 的 last=-1 弃字面量 token `last`（主线必失败、e2e 自证回显掩盖，F-2）改 probe + 数 flash info 扇区表下发数字；断链重放一律不自动拉起后端（disconnect 探针交还契约不再被重放破坏，F-3）；watch --halt 的 halt 窗口 Ctrl+C 也补发 resume（F-4）；工程卫生（undefined/ 会话残留清理 + wireless cfg 入库 + tag v0.4.34）；文档校准（435 单测 / 250 断言 / recipe 4 坏命令修复）；描述 24,570→**24,708 B**；单测 424→**435** |
| 第五轮 e2e 补强批（v0.4.36，audit F-5/F-6/P2-9/P2-10） | ✅ e2e print-only 段全部补最小断言（工具面 30 工具精确钉死、BLOCKED/read_only 家、超限/坏参、raw 命令替换封堵端到端回归）；flash_erase_sector 快乐路径入 e2e（显式 last 数字下发 + 默认 last=-1 扇区表解析）；watch / doctor CLI 首次入 e2e（CSV 采样 3 行 + doctor FAIL 契约）；假后端 banks 改真机 `#N :` 双 bank 形态（「probe bank 0 不覆盖 bank 1」的真机实测行为首次有自动化）；检查段 →**52**（此前口径 50 含 `def banner` 定义行，本次起按实际调用数计），全段带断言 |
| 第五轮重构批（v0.4.37，audit F-7/F-8） | ✅ op 字符串契约单一真源 `OpNames`（40+ 处调用点 + ReplaySafeOps 白名单全部引用常量，新增工具/改白名单从此编译期对齐）；SvdTools 弃 `"read_memory"`/`"write_memory"` 别名、寄存器读写按真实工具名归属流量，read_peripheral_register（纯读）显式入重放白名单；Parsing/ResultTag/TrafficLog/Tcl 四个叶子助手下沉 `Ocdup` 根命名空间（src/Ocdup/Common/），**Backend→Tools 与 Launcher→Backend 两处循环依赖解除**，层级回归单向 Cli→Tools→Backend→Launcher |
| 第五轮发布链加固批（v0.4.38，audit D8-1/D8-2） | ✅ publish.cmd：发布前检查工作树干净（脏树 = 发布仓库里不存在的版本，exit 3）、发布后 `ocdup.exe --version` 冒烟并回显版本 + commit sha；顺带排掉一枚环境雷——脚本里的 `find` 在 Git-Bash 派生 PATH 下会命中 GNU find（`/I`、`/C` 被当盘符路径：锁检查静默失效 / 递归扫全盘卡死），锁检查与计数全部改 findstr + 纯 cmd 计数；CI 加 concurrency 组（同 ref 旧跑自动取消）+ NuGet 缓存 |
| 现场实战批1·写路径与烧录安全（v0.4.39，session cad81f 校准实战驱动） | ✅ `write_memory` 增 `verify` 回读比对参数（写命令被接受 ≠ 值进去了——现场人肉「写后读回」×8 次的编排固化；不一致 ERROR 带地址/期望/实际）；`flash_write` 前置 halt 默认开（撞机铁律入编排，`allow_exec=false` 降级 NOTE 继续烧；burn CLI 加 `--no-halt`）；`read_memory` 宽读失败自动降级逐字节重试（session 实测 0x40020808 "Failed to read memory" 场景，text 带 fallback 标注 / json 小端重组）；e2e 53→**55** 段；单测 435→**449**；描述 24,708→**25,307 B** |
| 现场实战批2·观测与错误可操作性（v0.4.40） | ✅ watch 骑字界截断修复（audit 附二 P3：`(addr&3)+size>4` 跨两字读，u32@x…1/2/3、u16@x…3 不再静默截断，e2e 断言翻转钉死）；断链文案从「可能已生效」升级为确定性证据（流量日志有 cmd 无 rsp = 已下发、效果未确认，写类重连后回读定案）；新增 `KnownIssues` 已知故障表（DP cannot read IDR=目标断电/SWD 断线等，命中附行动指引，挂断链文案与启动失败输出尾部）；单测 449→**468** |
| 现场实战批3·符号工作流与技能沉淀（v0.4.41，含复核收尾） | ✅ SKILL.md 新增『符号层 L1 实战纪律』（**list_variables「无用」系现场误诊**：错拿参考程序 axf，工程 objects/*.axf 里业务变量全部按名可查；禁手工 fromelf 地址簿——版本移位后手记地址会落进别的变量）；烧录守则补前置 halt 默认行为；故障路径补 DP 断电指引与断链「已下发未确认」语义；插件 0.4.8→**0.4.9**；复核收尾：csproj Version 0.4.38→**0.4.41**（`--version`/MCP ServerInfo 取程序集版本，三批 commit 已标版本但程序集漏 bump）、KnownIssues 补中文 Windows socket 消息模式（session cad81f 现场原文「远程主机强迫关闭」——英文模式在中文系统不命中） |
| 并发收口批（v0.4.42，[docs/round6-plan.md](docs/round6-plan.md) 批 A，serve 动工前置） | ✅ **P1 心跳闸许可泄漏修复**：ProbeIdleAsync 判空 return 曾在 try 之外，拿闸与读 _client 之间被并发作废命中即永久泄漏 `_channelGate` 许可（之后全部命令挂死，且被 Timer 外壳 catch 吞得无影无踪）；**P2 「定向失效」死分支删除**：ExecuteAsync catch 里 `used.Client` 恒 default，`else Invalidate()` 把「失败与清理之间」并发新连接一起杀掉——正是 v0.4.31 要防的竞态原样回归，失效统一由 ExecuteOnceAsync 的 catch 负责；**RestartAsync 全程持 `_connectGate`**（对齐 StopAsync 不变量；AcquireAsync 拆闸壳+`AcquireCoreAsync` 无闸内核——闸不可重入，持闸走闸壳会自死锁），set_target 并发不再杀刚拉起进程/让并发工具用旧 cfg 拉起；闸纪律回归测试四件（ChannelGateDisciplineTests，假 TCL-RPC 服务端：注入 null/未连接不拿闸/成功归位/超时归位+定向失效）；单测 469→**473** |
| 新人体验批（v0.4.43，round6-plan 批 E） | ✅ **doctor `--init`**：自动生成最小安全集 ocd.json（自带说明注释、绝不覆盖已有；binary/scripts 就绪才能生成；生成内容纯函数化+7 断言钉死——权限块整块不落盘防漂移、chip_id_map 留空待首次 connect 回填 DEV_ID）；**探针缺失 FAIL→WARN**（纯软件环境可拿 exit 0 绿灯，「环境坏了」与「没插硬件」可区分；e2e 契约改环境无关钉法：探针检查永不 FAIL）；**README 快速开始重构**：平台声明（仅 Windows 10/11）+ OpenOCD 支持矩阵（STM32 官方版 / AT32 厂商 fork / PY32 烧录须自构建、调试观察官方版可）+ 补「4. 发布」步（此前注册指向 gitignore 的 publish/ 必踩坑）+ 真实 CLI 调用方式（`dotnet run --project src/Ocdup -- doctor`）+ 顶部英文 TL;DR 与术语表（DSH/撞机铁律/钥匙板/锁芯板/atopenocd-py32）；新增 **docs/troubleshooting.md**（KnownIssues 速查表/断链「已下发未确认」/文件锁/BLOCKED 解除/救板入口收拢）；**ocd.json.example 安全默认修正**（`allow_raw_command` true→false 与文档一致、`flash_max_bytes` 1MB→0 不限、chip_id_map 改「留空回填」工作流）；LOCAL-MACHINE.example.md 脱敏模板入库、pacman 笔误修复；单测 473→**475** |
| 样板收敛批（v0.4.44，round6-plan 批 B，八项落地+B1 勘误撤回） | ✅ **B1 撤回（审计勘误）**：15 处 `catch (BackendException) return Message` 里的 9 处「纯样板」实际都把输出组装进带头报告（`halt issued…`/`flash banks:…`/`ran:…`），扁平化 ExecuteSafeAsync 会把失败输出从裸 `ERROR:` 变成「成功头+错误体」（halt 失败还会带误导 next 行）——是契约变更不是零风险收敛，catch 样板根治挂长期结构题（D3）；**落地八项**：进度泵 scope `FlashProgress.RunWithPumpAsync`（3 处样板合一）、SvdTools `ResolveRegister`（2×20 行前导合一）、`Parsing.HexAddressError/HexWordError`（11 处文案合一，样例值参数化防漂移）、`Parsing.LooksLikeFailure`（两份同实现合一）、read_memory JSON `JsonReadReport`（正常/降级两段合一，fallback 参数化——v0.4.39 e2e 形态钉死）、`PermissionGate.ReadOnlyUnlockHint` 常量（disconnect/set_target 手写指引取正源）、BackendSession 9 处端点手写改 `Endpoint(cfg)`、`CliPrelude`（watch/rtt/burn/verify 四胞胎前导合一）；收益在单一真源（改文案一处生效）非行数（净 +199/−193 持平）；文案契约零漂移的直接证据=e2e 55 段全绿 |
| 正确性小项批（v0.4.45，round6-plan 批 C，十项落地+三处勘误） | ✅ **C1 双保险**：read_memory 超过 int 范围（count×width >2 GB）前置拒绝（原先字节降级路径 `(int)totalBytes` 会静默截断为负，mdb 带负 count 下发）+ 配置层 `memory_read_max_bytes` 上限 int.MaxValue（TakeLong 加 max 参数，报错带「大快照走 dump_memory」指引）；**C2 dump 哈希/预览整段异步化**（64MB 级同步读循环曾占死线程池线程）；**C3 未知首参不再静默落 stdio 挂起**（拼错子命令/未知选项直接报错 exit 2，无参数=stdio 不变，行为变严已实测）；**C4 行为级防漂移测试**（白名单 10 键逐一打可观测补丁值+白名单集与用例集互锁——白名单加键忘接 ApplyFrom 的「接受但无效」从此必红；现状无 bug，防的是漂移口）；**C5** WithRuntimeChanges/WithTargetChange 四个集合字段显式拷贝断开别名陷阱（+2 单测钉「改克隆体不动原实例」）；**C6** ProbePortAsync 调用方取消不再吞成「端口不通」（linger 循环取消语义恢复，StopAsync 不再假报 backend stopped）；**C8** ELF 缓存按 mtime 最旧淘汰（原 Keys.First() 的「最旧先走」注释与 Dictionary 迭代序不符）；**C9 勘误**：单字 `Extract(uint,…)` 并非死代码（long[] 重载 1 字快速路径在调它），只修正注释；**C12** rtt 数据端口重试补 IOException/ObjectDisposedException；**C13** doctor 透传取消令牌；单测 475→**479** |
| 结构拆分批（v0.4.46，round6-plan 批 D，D3 仍挂起） | ✅ **D1** OpenOcdLauncher(547 行)拆三件：`Win32Job`（Win32 Job Object interop 整段独立成文件）+ `OutputRingBuffer`（环形缓冲+差分切片 SliceNewLines/截尾 TailLines 纯函数随缓冲迁走，测试引用同步更新 9 处）；Launcher 保留 MaxBufferLines 公开常量与 CapturesProcessOutput（进程状态属生命周期）；**D2** `ConfigKeys` 常量类（对齐 OpNames 先例）：权限键名收口四处散布（RuntimePatchableKeys/TrackedKeys/ConfigTools 手写 JSON/PermissionGate.Blocked 的 setting 名）+ 来源标签常量化（"(default)"/"(runtime)"/"(runtime via set_target)"/"env OCD_READONLY"/"ocd_json_error"）；非权限类键刻意不收编（单文件字面量无漂移面）；纯移动/常量收口零行为变更，单测 479 / e2e 55 段 / 预算 25,307 不变 |
| 真机批 T（v0.4.47，round6-plan 批 T，AT32F403AVGT7 真机执行） | ✅ **A-9 定案**：halt 态裸 `reg pc` = `pc (/32): 0x08005896`（冒号+(/32) 结构如注释所记，值 8 位 hex——此前记载的 10 位形态未再现，解析代码无需动，注释已修正；附带实测 running 态 fork 报 "Could not read register"，ocdup 只在 halt 后读寄存器，不受影响）；**F-2 定案+修复**：fork 的 `flash info` 不打逐扇区行、只有 `sector num: 0x100` 摘要行——CountSectors 加摘要行 fallback（hex/decimal 都认、`#` 行优先，真机原文逐字入测 +3 用例），**fork 上 flash_erase_sector 默认 last=-1 从「解析不出带指引报错」变为可用**；真机全链只读验证绿：connect 认芯（DEV_ID 0x344→AT32F403A）+ 双 bank 布局、向量表读写、符号层（s_po@0x20000069 / s_ax@0x2000150c，120 变量按名可查）、halt/resume、read_memory 降级探针 5 发未触发（偶发，e2e 已有确定性覆盖）、C7 慢启动未复现（继续挂起）；**板上固件与三个已知镜像全不匹配**（halt 态 verify 三连 FAILED）——flash_write 真烧验证待定「烧哪个版本」（固件发布决策）；单测 479→**482** |
| 审查快赢批（v0.4.48，docs/audit-2026-12-07.md P0 七项落地） | ✅ **发布收敛单文件**：publish.cmd 发布步加 `-r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded` + 发布前 `rd publish` 清残留（`.hotold-tmp-*` 不再进产物）——46 文件/6.0MB → **1 个 ocdup.exe**（DebugType=embedded 保 traceback 行号，不用 none；旗标走 publish 参数不动 csproj——全局 RuntimeIdentifier 会把 Debug 产物挪进 win-x64/ 子目录、断 e2e/measure_tools 路径；踩坑记录：`EnableCompressionInSingleFile` 在 net8 框架依赖单文件上 NETSDK1176 不支持，捆绑压缩只限自包含发布，已撤）；**README 数字校准**（435→482 单测、自相矛盾的 52/50→55 检查段）+ 通用注册示例 `publish/ocdup.dll` → `publish/ocdup.exe`（单文件后 dll 不存在，照旧文档注册=启动失败）+ 发布命令行同步单文件旗标；**CI 加 zcode-panel job**（tsc + 三测试文件 + `git diff --exit-code dist/`——此前 ZCode 面板完全在 CI 外，解析层回归与忘 rebuild dist 全靠人肉）；flash_write 描述补 `command_timeout_seconds` 指引（大镜像/慢时钟超默认 60s 命令超时，预算 25,307→25,419≤25,500）；**ocd.json.example 撤陷阱行**：`flash_allowed_paths: ["build/"]` 删除（默认不限；Keil 产物在 Objects/、Output/——照抄示例=第一次烧录必 BLOCKED；dump_allowed_paths 默认本就是 dumps/ 保持原样；加 `//whitelists` 注释键交代两默认）；round6-plan 对 serve-mode-design.md 的引用标注「本地 WIP 未入库」（不代作者入库）；审查报告全文入库 `docs/audit-2026-12-07.md`（P1/P2 路线图在案）。报告勘误：称 dump_allowed_paths 默认 []（不限）不准——代码默认 `dumps/`（OcdConfig.cs），README 权限表本来就对 |
| S5 打包与客户端注册 | 🟡 已注册进 DSH（desktop + web 两个 profile）与 ZCode（`mcp.servers` 条目 + `ocdup-zcode` 插件，均指 `publish/ocdup.exe`）；换机第一步先跑 `ocdup doctor`（v0.4.15） |

后续里程碑（条件断点、L3 协议字典、与 acccom 的串口协同、多后端注册表 Q8 等）见
[设计文档第 12 节](docs/design-plan.md)。
