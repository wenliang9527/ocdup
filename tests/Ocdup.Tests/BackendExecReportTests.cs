using Ocdup;
using Ocdup.Tools;

namespace Ocdup.Tests;

/// <summary>
/// audit-2026-12-07 P1-10：BackendTools / ExecTools 曾是覆盖率双 0% 文件——编排全靠
/// 18 秒 e2e 兜底。本文件钉住两个文件的纯函数切面（halt/reset 报告组装、核心寄存器行、
/// connect 附带探测的降级文案、targets 摘要回退、构建指纹），改动这些编排时不必依赖
/// e2e 才知道坏没坏。文案断言逐字钉死 = 用户可见契约。
/// </summary>
public class BackendExecReportTests
{
    // ---- ExecTools：halt/reset 报告组装 ----

    [Fact]
    public void HaltReport_WithOutputAndRegs_PinsExactContract()
    {
        var report = ExecTools.FormatHaltReport("halt 500", "target halted in Debug mode", "core registers: pc=0x08005896");
        Assert.Equal(
            "halt issued (halt 500).\n" +
            "target halted in Debug mode" +
            "\ncore registers: pc=0x08005896" +
            "\nnext: read/write now works reliably; call resume when done.",
            report);
    }

    [Fact]
    public void HaltReport_EmptyOutputAndRegs_UsesNoOutputLine()
    {
        var report = ExecTools.FormatHaltReport("halt", "", "");
        Assert.Equal(
            "halt issued (halt).\n" +
            "(no output - check the target state with status)" +
            "\nnext: read/write now works reliably; call resume when done.",
            report);
    }

    [Fact]
    public void ResetReport_PinsContract_RegsOnlyWhenHaltMode()
    {
        Assert.Equal("reset run issued.\n(nop)", ExecTools.FormatResetReport("run", "(nop)", ""));
        Assert.Equal("reset halt issued.\nout\ncore registers: pc=0x08000000", ExecTools.FormatResetReport("halt", "out", "core registers: pc=0x08000000"));
    }

    // ---- CoreRegs：A-9 真机形态逐字入测（批 T 定案：`pc (/32): 0x08005896`，8 位 hex）----

    [Fact]
    public void CoreRegLine_HaltStateAtopenocdForm_Parses()
    {
        Assert.Equal("pc=0x08005896", ExecTools.CoreRegLine("pc", "pc (/32): 0x08005896"));
    }

    [Fact]
    public void CoreRegLine_xPsrName_Parses()
    {
        Assert.Equal("xPSR=0x01000000", ExecTools.CoreRegLine("xPSR", "xPSR (/32): 0x01000000"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not found")]
    [InlineData("pc: garbage")]
    public void CoreRegLine_Unparsable_ReturnsEmpty(string raw)
    {
        Assert.Equal("", ExecTools.CoreRegLine("pc", raw));
    }

    [Fact]
    public void FormatCoreRegs_JoinsTwoSpaces_EmptyHidesLine()
    {
        Assert.Equal("", ExecTools.FormatCoreRegs(new List<string>()));
        Assert.Equal(
            "core registers: pc=0x08005896  lr=0x08002145",
            ExecTools.FormatCoreRegs(new List<string> { "pc=0x08005896", "lr=0x08002145" }));
    }

    // ---- BackendTools：connect 附带探测的降级文案（e2e 覆盖不到的超时分支）----

    [Fact]
    public void IdentifyNotes_OfflineVsDropped_AreDistinctContracts()
    {
        var offline = BackendTools.IdentifyOfflineNote();
        var dropped = BackendTools.IdentifyDroppedNote();
        Assert.StartsWith("chip identity: unavailable", offline);
        Assert.StartsWith("chip identity: unavailable", dropped);
        // 断电/接线场景 vs 超时/通道场景——行动指引不同，文案必须可区分
        Assert.Contains("did not answer", offline);
        Assert.Contains("the connection itself is fine", dropped);
        Assert.NotEqual(offline, dropped);
    }

    [Fact]
    public void FlashLayoutNotes_PinsFourForms()
    {
        Assert.Contains("target mismatch", BackendTools.FlashLayoutSkippedMismatch());
        Assert.Contains("no flash banks", BackendTools.FlashLayoutNoBanks());
        Assert.Equal("flash layout:\n#0 : at32f435zmt7.flash", BackendTools.FlashLayoutOk("#0 : at32f435zmt7.flash"));
        var un = BackendTools.FlashLayoutUnavailable("Could not read register");
        Assert.StartsWith("flash layout: unavailable (Could not read register)", un);
        Assert.Contains("the connection itself is fine", un);
    }

    // ---- FormatTargets：三形态（空 / 可解析 / 不可解析回退原文）----

    [Fact]
    public void FormatTargets_Empty_AsksForTargetCfg()
    {
        Assert.Equal("(none - is target_cfg set in ocd.json?)", BackendTools.FormatTargets(""));
    }

    [Fact]
    public void FormatTargets_RealTable_SummarizesOneLine()
    {
        var table = "    TargetName         Type       Endian TapName            State\n" +
                    "--  ------------------ ---------- ------ ------------------ ----------\n" +
                    " 0* at32f435zmt7       cortex_m   little at32f435zmt7.cpu   halted\n";
        Assert.Equal("0* at32f435zmt7 (cortex_m, little) halted", BackendTools.FormatTargets(table));
    }

    [Fact]
    public void FormatTargets_Unparsable_FallsBackToRaw()
    {
        Assert.Equal("gibberish", BackendTools.FormatTargets("gibberish"));
    }

    // ---- BuildInfo 构建指纹（P1-13）：--version / status 共用 ----

    [Fact]
    public void BuildFingerprint_PinsShape_AndStableWithinProcess()
    {
        Assert.Matches(@"^ocdup build: \d+\.\d+\.\d+ \(mvid [0-9a-f]{8}\)$",
            $"ocdup build: {BuildInfo.VersionShort()} (mvid {BuildInfo.MvidShort()})");
        // 同一进程内两次取值一致——升级比对的判据就是这份稳定性
        Assert.Equal(BuildInfo.MvidShort(), BuildInfo.MvidShort());
    }
}
