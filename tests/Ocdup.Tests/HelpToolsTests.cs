using System.ComponentModel;
using System.Reflection;
using ModelContextProtocol.Server;
using Ocdup.Tools;

namespace Ocdup.Tests;

/// <summary>
/// P2-15（audit-2026-12-07）两段式描述的防漂移测试：
/// ① attributes 真的瘦了（每个工具描述 ≤300 字符——预算门禁的结构性前提）；
/// ② HelpCatalog 与真实工具面一一对应（无陈旧键、无漏键）；
/// ③ help 概览覆盖全部工具、详情含判定词表；
/// ④ 原文保真——每个工具的目录长段都在（help 是瘦身后的唯一细节出口）。
/// </summary>
public class HelpToolsTests
{
    private static List<(string Name, string Short)> ToolShorts()
    {
        var list = new List<(string, string)>();
        foreach (var type in typeof(HelpTools).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<McpServerToolTypeAttribute>() is null) continue;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.GetCustomAttribute<McpServerToolAttribute>() is not { } attr) continue;
                list.Add((attr.Name ?? method.Name,
                    method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? ""));
            }
        }
        return list;
    }

    [Fact]
    public void ToolSurface_Is31_WithHelp()
    {
        var tools = ToolShorts();
        Assert.Equal(31, tools.Count);
        Assert.Contains(tools, t => t.Name == "help");
    }

    [Fact]
    public void AllDescriptions_AreShort_SlimmingActuallyHappened()
    {
        foreach (var (name, shortDesc) in ToolShorts())
            Assert.True(shortDesc.Length <= 300,
                $"tool '{name}' description is {shortDesc.Length} chars - the two-phase split regressed");
    }

    [Fact]
    public void HelpCatalog_MatchesToolSurface_NoStaleEntries()
    {
        var names = ToolShorts().Select(t => t.Name).ToHashSet();
        Assert.Empty(HelpCatalog.Details.Keys.Except(names));   // 无陈旧条目
        // 无漏条目(30 个原描述全在目录);唯一豁免 = help 自身——它的详情就是短描述
        Assert.Equal(new HashSet<string> { "help" }, names.Except(HelpCatalog.Details.Keys).ToHashSet());
    }

    [Fact]
    public async Task Help_Overview_CoversEveryTool()
    {
        var overview = await HelpTools.Help(null);
        Assert.Contains("31 tools", overview);
        foreach (var (name, _) in ToolShorts())
            Assert.Contains($"  {name}: ", overview);
    }

    [Fact]
    public async Task Help_Detail_KeepsVerdictVocabulary_UnknownToolErrors()
    {
        var fw = await HelpTools.Help("flash_write");
        Assert.Contains("OCDUP-RESULT: flash-write=", fw);      // 判定词表必须在详情里
        Assert.Contains("INCONCLUSIVE", fw);
        var unknown = await HelpTools.Help("nope");
        Assert.StartsWith("ERROR: unknown tool 'nope'", unknown);
    }
}
