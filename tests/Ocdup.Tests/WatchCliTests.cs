using Ocdup.Backend;
using Ocdup.Cli;

namespace Ocdup.Tests;

/// <summary>watch CLI（M-watch）的纯函数面：选项解析、对齐取值、行渲染。</summary>
public sealed class WatchCliTests : IDisposable
{
    private readonly string _dir;

    public WatchCliTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ocdup-watch-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 临时目录尽力清理 */ }
    }

    private Ocdup.Config.OcdConfig Config()
    {
        var path = Path.Combine(_dir, "ocd.json");
        File.WriteAllText(path, "{}");
        return Ocdup.Config.OcdConfig.LoadFrom(path);
    }
    // ── WatchOptions.Parse ──

    [Fact]
    public void Parse_Defaults_WithoutNames_ProduceError()
    {
        var o = WatchOptions.Parse([]);
        Assert.False(o.Help);
        Assert.Equal(250, o.IntervalMs);
        Assert.Equal("pretty", o.Format);
        Assert.False(o.Halt);
        Assert.Equal(0, o.Count);
        Assert.Empty(o.Names);
        Assert.Contains(o.Errors, e => e.Contains("no variable to watch"));
    }

    [Fact]
    public void Parse_RepeatableNames_AndCommaSplitting()
    {
        var o = WatchOptions.Parse(["--name", "a", "--name", "b,c"]);
        Assert.Equal(["a", "b", "c"], o.Names);
        Assert.Empty(o.Errors);
    }

    [Fact]
    public void Parse_InlineEqualsForm()
    {
        var o = WatchOptions.Parse(["--name=gCounter", "--elf=fw.elf", "--interval=100"]);
        Assert.Equal(["gCounter"], o.Names);
        Assert.Equal("fw.elf", o.ElfPath);
        Assert.Equal(100, o.IntervalMs);
        Assert.Empty(o.Errors);
    }

    [Fact]
    public void Parse_AllOptions()
    {
        var o = WatchOptions.Parse(["--name", "x", "--interval", "20", "--format", "CSV", "--halt", "--count", "5"]);
        Assert.Equal(20, o.IntervalMs);
        Assert.Equal("csv", o.Format);
        Assert.True(o.Halt);
        Assert.Equal(5, o.Count);
        Assert.Empty(o.Errors);
    }

    [Fact]
    public void Parse_Help_SuppressesNameError()
    {
        var o = WatchOptions.Parse(["--help"]);
        Assert.True(o.Help);
        Assert.Empty(o.Errors);
    }

    [Theory]
    [InlineData("--interval", "abc")]
    [InlineData("--interval", "5")]       // 低于 20
    [InlineData("--interval", "600001")]  // 高于上限
    public void Parse_RejectsOutOfRangeInterval(string flag, string value)
    {
        var o = WatchOptions.Parse(["--name", "a", flag, value]);
        Assert.Contains(o.Errors, e => e.Contains("interval"));
    }

    [Fact]
    public void Parse_RejectsUnknownOption_AndBadFormat()
    {
        var o = WatchOptions.Parse(["--name", "a", "--foo", "--format", "xml"]);
        Assert.Contains(o.Errors, e => e.Contains("unknown option '--foo'"));
        Assert.Contains(o.Errors, e => e.Contains("format 'xml'"));
    }

    [Fact]
    public void Parse_MissingValue_ReportsOption()
    {
        var o = WatchOptions.Parse(["--name", "a", "--interval"]);
        Assert.Contains(o.Errors, e => e.Contains("option '--interval' needs a value"));
    }

    // ── WatchValue.Extract:mdw 对齐字 → 小端摘标量 ──

    [Theory]
    [InlineData(0x20000010, 1, 0x11u)]  // 对齐 u8:取最低字节
    [InlineData(0x20000011, 1, 0x22u)]  // 非对齐 u8:按地址低 2 位移位
    [InlineData(0x20000013, 1, 0x44u)]
    [InlineData(0x20000012, 2, 0x4433u)] // 半字对齐 u16
    [InlineData(0x20000010, 4, 0x44332211u)]
    public void Extract_ShiftsByAddressAlignment(long address, int size, uint expected)
    {
        // 小端内存 0x11 0x22 0x33 0x44 → mdw 读回 word = 0x44332211
        Assert.Equal(expected, WatchValue.Extract(0x44332211u, address, size));
    }

    // ── v0.4.40（audit 附二 P3）：骑字界变量要跨两个字，此前恒发单字读、值被静默截断 ──

    [Theory]
    [InlineData(0x20000010, 4, 1)]  // 对齐 u32：单字
    [InlineData(0x20000012, 4, 2)]  // gUnaligned 形态（e2e 夹具）：骑字界 → 两字
    [InlineData(0x20000011, 4, 2)]  // x…1 起的 u32：同样骑
    [InlineData(0x20000013, 2, 2)]  // u16 @x…3：低半字在 word0、高半字在 word1
    [InlineData(0x20000012, 2, 1)]  // 半字对齐 u16：单字够
    [InlineData(0x20000013, 1, 1)]  // u8 永远单字
    public void WordCount_StraddlingVariablesNeedTwoWords(long address, int size, int expected)
        => Assert.Equal(expected, WatchValue.WordCount(address, size));

    [Fact]
    public void Extract_WordArray_ReassemblesStraddlingWord()
    {
        // word0=0x22221100 @0x20000010，word1=0x00004433 @0x20000014：
        // u32 @0x20000012 的小端字节 = 00(u10) 11(u11) | 33 22? — 精确算：
        // 字节流 = 00 11 22 22 33 44 00 00（小端），offset=2 起 4 字节 = 22 22 33 44 → 0x44332222
        var words = new long[] { 0x22221100, 0x00004433 };
        Assert.Equal(0x44332222u, WatchValue.Extract(words, 0x20000012, 4));
        // u16 @0x20000013：字节流 offset=3 起 2 字节 = 22 33 → 0x3322
        Assert.Equal(0x3322u, WatchValue.Extract(words, 0x20000013, 2));
    }

    [Fact]
    public async Task SampleCore_StraddlingVariable_ReadsTwoWords()
    {
        var commands = new List<string>();
        var vars = new List<ElfSymbol> { new("gUnaligned", 0x20000012, 4) };
        var values = await WatchCli.SampleCoreAsync(
            (cfg, cmd, start, ct, op) =>
            {
                lock (commands) commands.Add(cmd);
                return Task.FromResult("0x20000010: 22221100 \n0x20000014: 00004433 ");
            },
            Config(), vars, halt: false, CancellationToken.None);

        Assert.Equal([0x44332222u], values);
        lock (commands)
            Assert.Equal(["mdw 0x20000010 2"], commands); // 双字读，不再是被截断的单字
    }

    [Theory]
    [InlineData(1, 0xab, "0xab")]
    [InlineData(2, 0xbeef, "0xbeef")]
    [InlineData(4, 0xdeadbeef, "0xdeadbeef")]
    public void FormatHex_WidthFollowsSize(int size, uint value, string expected)
    {
        Assert.Equal(expected, WatchValue.FormatHex(value, size));
    }

    // ── 渲染 ──

    [Fact]
    public void RenderCsv_TimeThenDecimalValues()
    {
        var vars = new List<ElfSymbol> { new("gCounter", 0x20000004, 4), new("flag", 0x20000010, 1) };
        var line = WatchCli.RenderCsv(new DateTime(2026, 10, 6, 10, 0, 1, 123), vars, [0x42, 1]);
        Assert.Equal("10:00:01.123,66,1", line);
    }

    [Fact]
    public void RenderPretty_AlignedNames_HexAndDecimal()
    {
        var vars = new List<ElfSymbol> { new("gCounter", 0x20000004, 4), new("flag", 0x20000010, 1) };
        var line = WatchCli.RenderPretty(new DateTime(2026, 10, 6, 10, 0, 1, 123), vars, [0x42, 1]);
        Assert.Equal("10:00:01.123  gCounter=0x00000042 (66)  flag    =0x01 (1)", line);
    }

    // ── v0.4.30：csv 形态的人读信息走 stderr（stdout 只许表头+数据行）──

    [Theory]
    [InlineData("csv", true)]
    [InlineData("CSV", true)]   // 大小写不敏感
    [InlineData("pretty", false)]
    [InlineData("", false)]
    public void NotesToStderr_OnlyForCsv(string format, bool expected)
    {
        Assert.Equal(expected, WatchCli.NotesToStderr(format));
    }

    // ── ResolveWatchableSymbols（v0.4.53 P2-8 从 RunAsync 拆出的逐名解析纯函数面）──

    [Fact]
    public void ResolveWatchable_ExactHitsSelected_OversizeSkippedWithWarning()
    {
        var symbols = new List<ElfSymbol>
        {
            new("gCounter", 0x20000004, 4),
            new("gBig", 0x20000010, 8),
            new("flag", 0x20000020, 1),
        };
        var err = new StringWriter();

        var watchable = WatchCli.ResolveWatchableSymbols(
            symbols, new[] { "gCounter", "gBig", "flag" }, err);

        Assert.Equal(new[] { "gCounter", "flag" }, watchable.Select(s => s.Name));
        var text = err.ToString();
        Assert.Contains("WARNING: skipping 'gBig' (8 bytes)", text);
        Assert.Contains("use dump_memory at 0x20000010", text);
    }

    [Fact]
    public void ResolveWatchable_DuplicateAddress_SkippedWithGuidance()
    {
        // 重名（static in multiple units）：无法按名唯一落址 → 跳过并给 dump_memory 引导。
        var symbols = new List<ElfSymbol> { new("dup", 0x20000000, 4), new("dup", 0x20000008, 4) };
        var err = new StringWriter();

        var watchable = WatchCli.ResolveWatchableSymbols(symbols, new[] { "dup" }, err);

        Assert.Empty(watchable);
        Assert.Contains("is defined at 2 addresses", err.ToString());
    }

    [Fact]
    public void ResolveWatchable_NotFound_GivesCaseInsensitiveSuggestions()
    {
        // 未找到：给最多 3 个大小写不敏感的「Did you mean」建议（与 read_variable 同款引导）。
        // 夹具用 4 个 gcount 的大小写变体（长度一致才可能命中——gCounter 这类长名不算），
        // 顺带钉死 Take(3) 封顶：4 个候选只报前 3 个（按符号表顺序）。
        var symbols = new List<ElfSymbol>
        {
            new("GCount", 0x20000004, 4),
            new("gcounT", 0x20000008, 4),
            new("GCOUNT", 0x2000000C, 4),
            new("gCOUNt", 0x20000010, 4),
        };
        var err = new StringWriter();

        var watchable = WatchCli.ResolveWatchableSymbols(symbols, new[] { "gcount" }, err);

        Assert.Empty(watchable);
        var text = err.ToString();
        Assert.Contains("variable 'gcount' not found in the symbol table", text);
        Assert.Contains("Did you mean: GCount, gcounT, GCOUNT?", text);
    }

    [Fact]
    public async Task SampleLoop_CtrlCMidRun_CarriesSampleCountOut()
    {
        // t-0453 复核 P1-1 回归钉：Ctrl+C（OCE）必须被 SampleLoopAsync 内部捕获、
        // 累计采样数随元组带回——首版拆分让 OCE 穿出，调用方元组赋值整体不完成，
        // done 行恒打 "done: 0"（复核用双版本同夹具对照实证：23 拍后取消，旧版
        // done: 23 / 首版 done: 0）。夹具：假通道第 3 拍后取消 → 第 4 拍 OCE。
        var vars = new List<ElfSymbol> { new("gCounter", 0x20000004, 4) };
        using var cts = new CancellationTokenSource();
        var calls = 0;

        var (samples, backendLost, cancelled) = await WatchCli.SampleLoopAsync(
            Config(),
            vars,
            WatchOptions.Parse(new[] { "--name", "gCounter", "--interval", "20" }),
            cts.Token,
            (cfg, cmd, start, ct, op) =>
            {
                if (Interlocked.Increment(ref calls) == 3)
                    cts.Cancel();
                return Task.FromResult("0x20000004: 0000002a ");
            });

        Assert.Equal(3, samples);   // 取消前的 3 拍累计值不能丢
        Assert.False(backendLost);
        Assert.True(cancelled);
    }
}
