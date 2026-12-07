using System.Globalization;
using Ocdup.Backend;
using Ocdup.Config;
using Ocdup.Tools;

namespace Ocdup.Cli;

/// <summary>
/// `ocdup watch`（M-watch，设计文档后置里程碑）：按符号名定时采样变量，盯曲线/调参。
/// 独立 CLI 而非 MCP 工具——长时运行会占死 MCP 控制通道（C1 串行），且 stdout 重定向
/// 成 CSV 文件画曲线更顺手。全部复用既有层：ocd.json 配置、BackendSession 控制通道、
/// ElfSymbols 符号表（与 read_variable 同一套路径解析）。变量值读法：mdw 按对齐地址
/// 读一个 32 位字，按小端移位掩码摘出 1/2/4 字节——兼容非对齐的 u8/u16 符号。
/// </summary>
public static class WatchCli
{
    /// <summary>退出码（对齐 burn/verify/rtt 家族 0/1/2/3）：0 = 正常结束（含 Ctrl+C）；
    /// 2 = 用法/配置/权限（BLOCKED）；3 = 后端或控制通道丢失。v0.4.31 起与家族一致。</summary>
    internal const int ExitUsage = 2;
    internal const int ExitBackend = 3;

    // RunAsync 是编排器（P2-8 拆分）：选项/权限/符号装载的守门 → 逐名解析（纯函数面）
    // → 开场清单 → 采样主循环。行为与拆分前逐字一致（stderr/stdout 分流、退出码、
    // Ctrl+C 与 30 连败的收尾形态全保留）。
    public static async Task<int> RunAsync(string[] args)
    {
        var options = WatchOptions.Parse(args);
        if (CliPrelude.TryHandleHelpAndErrors(options.Help, options.Errors, HelpText, "watch", out var front))
            return front; // Help=0 / 用法错=2（同 ExitUsage）

        var cfg = ConfigStore.Instance.Current;

        // --halt 每拍暂停目标固件再读：执行控制，与 halt 工具同级设防。
        if (options.Halt && PermissionGate.CheckExec(cfg, "watch --halt") is { } blocked)
        {
            Console.Error.WriteLine(blocked);
            return ExitUsage;
        }

        List<ElfSymbol> symbols;
        try
        {
            symbols = SymbolTools.LoadSymbols(cfg, options.ElfPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return ExitUsage;
        }

        // 逐名解析（见 ResolveWatchableSymbols）；全部落空 = 退出。
        var watchable = ResolveWatchableSymbols(symbols, options.Names, Console.Error);
        if (watchable.Count == 0)
        {
            Console.Error.WriteLine("ERROR: nothing to watch. list_variables shows what the ELF contains.");
            return ExitUsage;
        }

        // v0.4.30：csv 形态下人读信息（banner/变量清单/收尾）一律走 stderr——stdout 只许出现
        // CSV 表头与数据行，`> log.csv` 才拿得到干净可画曲线的文件（与 rtt 的「数据 stdout /
        // 进度 stderr」同一纪律；此前 banner 混进 stdout，绘图工具直接噎住）。
        var notes = NotesToStderr(options.Format) ? Console.Error : Console.Out;
        WriteBanner(notes, watchable, options);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true; // 自己收尾，不粗暴杀（--halt 途中保证 resume）
            cts.Cancel();
        };

        if (options.Format == "csv")
            Console.WriteLine("time," + string.Join(",", watchable.Select(s => s.Name)));

        // OCE 不会从这里穿出：SampleLoopAsync 把 Ctrl+C 捕获为 Cancelled=true 并把累计
        // 采样数随元组带回（t-0453 复核 P1-1——OCE 穿出会让调用方元组赋值整体不完成，
        // done 行恒打 0；双版本真对照实证过）。
        var (samples, backendLost, cancelled) =
            await SampleLoopAsync(cfg, watchable, options, cts.Token).ConfigureAwait(false);

        if (backendLost)
            return ExitBackend; // 与拆分前一致：后端判定丢失时不打 done 行

        // Ctrl+C：正常收尾。--halt 时收尾 resume 已在 SampleCoreAsync 的 finally 里发出
        //（v0.4.35 起含取消落在 halt 窗口的情形）；这里只提示核实目标状态。
        if (cancelled && options.Halt)
            notes.WriteLine("Ctrl+C: the final resume was sent; if the target still looks halted, run `resume` to check.");

        notes.WriteLine($"done: {samples} sample(s).");
        return 0;
    }

    /// <summary>
    /// 逐名解析（P2-8 拆出的纯函数面，err 可注入便于单测）：精确命中才可盯；>4 字节警告跳过
    /// （watch 只盯标量，大对象用 dump_memory）；重名/未找到给出与 read_variable 同款的引导。
    /// </summary>
    internal static List<ElfSymbol> ResolveWatchableSymbols(
        List<ElfSymbol> symbols, IReadOnlyList<string> names, TextWriter err)
    {
        var watchable = new List<ElfSymbol>();
        foreach (var name in names)
        {
            var exact = symbols.Where(s => s.Name == name).ToList();
            if (exact.Count > 1)
            {
                err.WriteLine($"ERROR: '{name}' is defined at {exact.Count} addresses (static in multiple units?) - " +
                              "watch by address is not supported; rename or pick one via dump_memory.");
                continue;
            }
            var symbol = exact.SingleOrDefault();
            if (symbol is null)
            {
                var ci = symbols.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
                err.WriteLine($"ERROR: variable '{name}' not found in the symbol table" +
                              (ci.Count > 0 ? " (names are case-sensitive). Did you mean: " + string.Join(", ", ci.Select(s => s.Name)) + "?" : "."));
                continue;
            }
            if (symbol.Size is not (1 or 2 or 4))
            {
                err.WriteLine($"WARNING: skipping '{name}' ({symbol.Size} bytes) - watch covers 1/2/4-byte scalars; " +
                              $"use dump_memory at {Parsing.Hex(symbol.Address)} for bigger objects.");
                continue;
            }
            watchable.Add(symbol);
        }
        return watchable;
    }

    /// <summary>开场清单（变量/间隔/形态/halt）——写往 notes（csv=stderr，pretty=stdout，见 NotesToStderr）。</summary>
    private static void WriteBanner(TextWriter notes, List<ElfSymbol> watchable, WatchOptions options)
    {
        var pad = watchable.Max(s => s.Name.Length);
        notes.WriteLine($"ocdup watch: {watchable.Count} variable(s) every {options.IntervalMs}ms " +
                        $"(format={options.Format}, halt={options.Halt switch { true => "on (firmware pauses each sample)", false => "off" }})");
        foreach (var s in watchable)
            notes.WriteLine($"  {s.Name.PadRight(pad)} @ {Parsing.Hex(s.Address)} ({s.Size} bytes)");
        notes.WriteLine("Ctrl+C to stop.");
    }

    /// <summary>
    /// 采样主循环（P2-8 拆出）：PeriodicTimer 每拍采一组值并按格式渲染到 stdout。
    /// 单拍失败提示走 Console.Error（独立于 notes 的人读通道，与拆分前一致）；失败按
    /// 1/10/30 梯度提示并计数续跑。Ctrl+C 在本方法内捕获为 Cancelled=true——OCE 不能
    /// 穿出：穿出时调用方的元组赋值整体不完成，累计采样数会丢成 0、done 行打错计数
    ///（t-0453 复核 P1-1）。返回 (完成采样数, 后端是否判定丢失, 是否 Ctrl+C 收尾)——
    /// 30 连败 = backendLost=true（调用方直接 ExitBackend，不打 done 行，与拆分前
    /// `return ExitBackend` 的收尾形态一致）。execute 为测试接缝（null = 生产通道
    /// BackendSession.Instance.ExecuteAsync，采样走 <see cref="SampleCoreAsync"/>）。
    /// </summary>
    internal static async Task<(int Samples, bool BackendLost, bool Cancelled)> SampleLoopAsync(
        OcdConfig cfg, List<ElfSymbol> watchable, WatchOptions options, CancellationToken ct,
        ExecuteFn? execute = null)
    {
        var exec = execute ?? BackendSession.Instance.ExecuteAsync;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.IntervalMs));
        var samples = 0;
        var failures = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                List<uint> values;
                try
                {
                    values = await SampleCoreAsync(exec, cfg, watchable, options.Halt, ct).ConfigureAwait(false);
                    failures = 0;
                }
                catch (BackendException ex)
                {
                    failures++;
                    if (failures == 1)
                        Console.Error.WriteLine($"!! sample failed ({ex.Message.Split('\n')[0]}) - retrying; " +
                                                "the connection recovers automatically.");
                    else if (failures % 10 == 0)
                        Console.Error.WriteLine($"!! still failing ({failures} samples in a row).");
                    if (failures >= 30)
                    {
                        Console.Error.WriteLine("ERROR: 30 consecutive failed samples - the backend is probably gone. Exiting.");
                        return (samples, true, false);
                    }
                    continue;
                }

                samples++;
                var now = DateTime.Now;
                Console.WriteLine(options.Format == "csv"
                    ? RenderCsv(now, watchable, values)
                    : RenderPretty(now, watchable, values));
                if (options.Count > 0 && samples >= options.Count)
                    break;
            }
            return (samples, false, false);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C：正常收尾形态之一（与 --count 到量同级），累计值必须随元组带回。
            return (samples, false, true);
        }
    }

    /// <summary>
    /// 人读信息（banner/变量清单/收尾行）是否走 stderr（纯函数，可单测）：csv 形态走——
    /// stdout 是数据通道（表头 + 行），重定向进文件的就是纯 CSV；pretty 形态无所谓，走 stdout。
    /// </summary>
    internal static bool NotesToStderr(string format) =>
        string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>采样执行通道接缝（签名与 BackendSession.ExecuteAsync 一致），测试注入假通道。</summary>
    internal delegate Task<string> ExecuteFn(OcdConfig cfg, string command, bool startIfNeeded, CancellationToken ct, string op);

    /// <summary>
    /// 采样核心（内部接缝，可单测）。P1 修复（v0.4.31，RttCli 同款）：Ctrl+C 落在
    /// halt→读取窗口时，采样 ct 已取消——finally 里的 resume 若还用它，
    /// 通道闸 WaitAsync(ct) 会直接抛 OCE，resume 永远到不了后端，目标被留在 halted。
    /// 所以收尾命令一律 <see cref="CancellationToken.None"/>：收尾必须真正发出去。
    /// v0.4.35（audit F-4）：halt 也移进 try——`halt 200` 要等目标停稳（≥200ms），
    /// 是取消高发窗口；halt 在 try 之外时，取消落在这里 finally 不执行，resume 不发。
    /// </summary>
    internal static async Task<List<uint>> SampleCoreAsync(ExecuteFn execute, OcdConfig cfg, List<ElfSymbol> vars, bool halt, CancellationToken ct)
    {
        try
        {
            if (halt)
                await execute(cfg, "halt 200", startIfNeeded: true, ct, OpNames.Watch).ConfigureAwait(false);
            var values = new List<uint>(vars.Count);
            foreach (var s in vars)
            {
                var aligned = s.Address & ~3L;
                // v0.4.40（audit 附二 P3 定案）：骑字界变量（u32 非对齐、u16 @x…3）需要跨两个字，
                // 此前恒发单字读、值被静默截断——读几个字由 WordCount 决定
                var wordCount = WatchValue.WordCount(s.Address, (int)s.Size);
                var output = await execute(cfg, $"mdw {Parsing.Hex(aligned)} {wordCount}", startIfNeeded: !halt, ct, OpNames.Watch).ConfigureAwait(false);
                if (!Parsing.TryParseMemoryOutput(output, 32, wordCount, out var words))
                    throw new BackendException($"could not read '{s.Name}' @ {Parsing.Hex(s.Address)}: {output.ReplaceLineEndings(" ").Trim()}");
                values.Add(WatchValue.Extract(words, s.Address, (int)s.Size));
            }
            return values;
        }
        finally
        {
            if (halt)
            {
                try
                {
                    await execute(cfg, "resume", startIfNeeded: false, CancellationToken.None, OpNames.Watch).ConfigureAwait(false);
                }
                catch (BackendException)
                {
                    // resume 失败不吞掉取样本身的结果；下一拍 halt 会先于一切执行
                }
            }
        }
    }

    // ── 渲染（纯函数，便于单测）──

    internal static string RenderCsv(DateTime time, IReadOnlyList<ElfSymbol> vars, IReadOnlyList<uint> values) =>
        $"{time:HH:mm:ss.fff}," + string.Join(",", values);

    internal static string RenderPretty(DateTime time, IReadOnlyList<ElfSymbol> vars, IReadOnlyList<uint> values)
    {
        var pad = vars.Max(s => s.Name.Length);
        var cells = vars.Zip(values, (s, v) => $"{s.Name.PadRight(pad)}={WatchValue.FormatHex(v, (int)s.Size)} ({v})");
        return $"{time:HH:mm:ss.fff}  " + string.Join("  ", cells);
    }

    private const string HelpText = """
        ocdup watch - sample ELF variables by name on a timer (M-watch)

        usage: ocdup watch --name <var> [--name <var2> ...] [options]

        options:
          --name <n>      variable name to watch (repeatable; commas also split)
          --elf <path>    .elf image (default: "elf_path" in ocd.json; relative to it)
          --interval <ms> sampling period, 20..600000 (default 250)
          --format <f>    pretty (default) or csv - csv rows: time,value1,value2,...
                          (in csv mode stdout carries ONLY the header+rows; the
                          banner, variable list and summary go to stderr, so
                          `> log.csv` yields a clean file for plotting)
          --halt          pause the firmware (halt/resume) around each sample for
                          consistent reads; needs allow_exec and pauses the target
          --count <n>     stop after n samples (default: until Ctrl+C)
          --help          this text

        exit codes:
          0  stopped normally (count reached or Ctrl+C)
          2  usage / config error / permission gate (BLOCKED) / no watchable symbol
          3  backend or control-channel lost (30 consecutive failed samples)

        config/backend come from ocd.json (OCD_CONFIG) exactly like the MCP tools;
        the OpenOCD backend is started on demand and cleaned up on exit.
        """;
}

/// <summary>`ocdup watch` 的命令行选项（解析为纯函数，可单测；错误攒在 Errors 里一次报告）。</summary>
public sealed record WatchOptions(
    IReadOnlyList<string> Names,
    string? ElfPath,
    int IntervalMs,
    string Format,
    bool Halt,
    int Count,
    bool Help,
    IReadOnlyList<string> Errors)
{
    public static WatchOptions Parse(string[] args)
    {
        var names = new List<string>();
        var errors = new List<string>();
        string? elf = null;
        var interval = 250;
        string format = "pretty";
        var halt = false;
        var count = 0;

        // v0.4.25：解析循环收敛进 ArgScanner（--key value / --key=value / 旗标 / help / 未知项）
        var scanner = new ArgScanner("watch", args,
            knownKeys: new[] { "--name", "--elf", "--interval", "--format", "--halt", "--count" },
            flags: new[] { "--halt" });
        while (scanner.Next(out var key, out var value))
        {
            switch (key)
            {
                case "--name":
                    if (value is not null)
                        names.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--elf":
                    elf = value;
                    break;
                case "--interval":
                    if (value is not null && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out interval) || interval is < 20 or > 600_000))
                    {
                        errors.Add($"interval '{value}' is out of range - use milliseconds between 20 and 600000.");
                        interval = 250;
                    }
                    break;
                case "--format":
                    if (value is not null && !value.Equals("pretty", StringComparison.OrdinalIgnoreCase) && !value.Equals("csv", StringComparison.OrdinalIgnoreCase))
                        errors.Add($"format '{value}' is not supported - use 'pretty' or 'csv'.");
                    else if (value is not null)
                        format = value.ToLowerInvariant();
                    break;
                case "--halt":
                    halt = true;
                    break;
                case "--count":
                    if (value is not null && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 0))
                    {
                        errors.Add($"count '{value}' is invalid - use a non-negative integer (0 = unlimited).");
                        count = 0;
                    }
                    break;
                default:
                    break; // 未知选项：ArgScanner 已报错且不消费下一个参数
            }
        }

        if (!scanner.Help && names.Count == 0)
            errors.Add("no variable to watch - pass --name at least once (list_variables shows what the ELF contains).");

        errors.AddRange(scanner.Errors); // 扫描器自己的缺值/未知错误并入统一报告
        return new WatchOptions(names, elf, interval, format, halt, count, scanner.Help, errors);
    }
}

/// <summary>变量取值工具（纯函数）：mdw 只能读对齐的 32 位字，小端移位掩码摘出 1/2/4 字节标量。</summary>
public static class WatchValue
{
    /// <summary>
    /// 该变量横跨几个对齐 32 位字（v0.4.40，audit 附二 P3）：地址低两位 + 尺寸越过字界
    /// （u32 @x…1/2/3、u16 @x…3）就需要两字——此前恒读单字，骑字界变量的值被静默截断。
    /// </summary>
    public static int WordCount(long address, int size) => (address & 3) + size > 4 ? 2 : 1;

    /// <summary>单字形态（<see cref="Extract(long[], long, int)"/> 的 1 字快速路径——批 C9 勘误：
    /// 此前注释称「保留给既有测试与简单调用」，实际生产采样循环经通用重载走到这里，是主路径的一环）。</summary>
    public static uint Extract(uint word, long address, int size) => size switch
    {
        1 => (word >> (int)((address & 3) * 8)) & 0xFF,
        2 => (word >> (int)((address & 3) * 8)) & 0xFFFF,
        _ => word,
    };

    /// <summary>
    /// 通用摘取：按小端把 1..2 个对齐字拼成字节流，再按地址低两位移位、按尺寸掩码。
    /// words 数量必须与 <see cref="WordCount"/> 一致（采样循环据此下发 mdw 读数；
    /// 入参用 long[] 与 Parsing.TryParseMemoryOutput 的产物直通，避免逐元素转换）。
    /// </summary>
    public static uint Extract(long[] words, long address, int size)
    {
        if (words.Length == 1)
            return Extract((uint)words[0], address, size);

        var stream = (uint)words[0] | ((ulong)(uint)(words.Length > 1 ? words[1] : 0) << 32);
        var shift = (int)(address & 3) * 8;
        var mask = size >= 4 ? 0xFFFF_FFFFUL : (1UL << (size * 8)) - 1;
        return (uint)((stream >> shift) & mask);
    }

    public static string FormatHex(uint value, int size) => size switch
    {
        1 => $"0x{value & 0xFF:x2}",
        2 => $"0x{value & 0xFFFF:x4}",
        _ => $"0x{value:x8}",
    };
}
