using System.ComponentModel;
using System.Reflection;
using System.Text;
using ModelContextProtocol.Server;

namespace Ocdup.Tools;

/// <summary>
/// P2-15（audit-2026-12-07）：两段式描述的取用端。工具的 [Description] 只保留一句能力
/// + 关键闸门指针（tools/list 是 LLM 每会话的固定 token 税，预算门禁见 measure_tools.py）；
/// 判定词表/闸门条件/真机边界/工作流细节在 HelpCatalog（原文逐字迁入），
/// 经本工具按名取用。概览与参数表用反射实时组装——与 attributes 单一真源，零漂移。
/// </summary>
[McpServerToolType]
public static class HelpTools
{
    [McpServerTool(Name = "help")]
    [Description("Detailed usage for any ocdup tool: verdict vocabulary, gate conditions, real-machine boundaries. No argument = a one-line catalog of every tool. Tool-list lines are intentionally terse (session token budget) - call this instead of guessing.")]
    public static Task<string> Help(
        [Description("Tool name, e.g. 'flash_write'; omit for the one-line catalog of all tools.")] string? tool = null)
    {
        var all = ToolInfos();
        if (string.IsNullOrWhiteSpace(tool))
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{all.Count} tools - one line each; call help(toolName) for the full contract:");
            foreach (var info in all)
                sb.AppendLine($"  {info.Name}: {info.Short}");
            return Task.FromResult(sb.ToString().TrimEnd());
        }

        var key = tool.Trim();
        var hit = all.FirstOrDefault(i => i.Name == key);
        if (hit is null)
            return Task.FromResult($"ERROR: unknown tool '{key}'. Call help with no argument for the catalog.");

        var s = new StringBuilder();
        s.AppendLine($"{hit.Name}: {hit.Short}");
        if (HelpCatalog.Details.TryGetValue(key, out var detail) && detail.Length > 0)
        {
            s.AppendLine();
            s.Append(detail);
        }
        if (hit.Params.Count > 0)
        {
            s.AppendLine();
            s.AppendLine("parameters:");
            foreach (var (pn, pd) in hit.Params)
                s.AppendLine($"  {pn}: {pd}");
        }
        return Task.FromResult(s.ToString().TrimEnd());
    }

    private sealed record ToolInfo(string Name, string Short, List<(string Param, string Desc)> Params);

    private static List<ToolInfo> ToolInfos()
    {
        var list = new List<ToolInfo>();
        foreach (var type in typeof(HelpTools).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<McpServerToolTypeAttribute>() is null) continue;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attr is null) continue;
                var shortDesc = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
                var ps = new List<(string, string)>();
                foreach (var p in method.GetParameters())
                {
                    // 框架注入参数(取消令牌/请求上下文)不在工具面上,也不带 Description
                    if (p.GetCustomAttribute<DescriptionAttribute>() is not { } pd) continue;
                    ps.Add((p.Name ?? "?", pd.Description));
                }
                list.Add(new ToolInfo(attr.Name ?? method.Name, shortDesc, ps));
            }
        }
        return list.OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
    }
}
