// PR-0 预检服务（docs/serve-mode-design.md §7）：hello-world Streamable HTTP + 假进度工具。
// 只绑回环（设计稿 D5）；stateless（§4 定案）；端口 7788（§6 目标端口）。
using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMcpServer(o => o.ServerInfo = new Implementation
{
    Name = "ocdup-serve-precheck",
    Version = "0.1.0",
})
.WithHttpTransport(o => o.Stateless = true)   // §4：stateless，每 POST 自带请求、无会话 GC
.WithToolsFromAssembly();

// 控制台留访问日志（预检期要看见 ZCode 什么时候连进来）；正式 daemon 的日志形态见 D9
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);

var app = builder.Build();
app.MapMcp("/mcp");
app.Run("http://127.0.0.1:7788");

[McpServerToolType]
public static class PrecheckTools
{
    [McpServerTool(Name = "ping")]
    [Description("Transport sanity check: returns 'pong' + server UTC time.")]
    public static string Ping() => $"pong @ {DateTime.UtcNow:HH:mm:ss.fff}Z";

    [McpServerTool(Name = "progress_demo")]
    [Description("Runs ~3s and emits 3 progress notifications when the call carries a progressToken - " +
                 "PR-0's key question: do progress notifications reach a stateless HTTP client inline in the POST response stream?")]
    public static async Task<string> ProgressDemo(
        RequestContext<CallToolRequestParams>? context = null,
        CancellationToken ct = default)
    {
        var server = context?.Server;
        var token = TryGetToken(context?.Params?.Meta);

        for (var i = 1; i <= 3; i++)
        {
            await Task.Delay(1000, ct);
            if (server is not null && token is not null)
            {
                // 与主产品 FlashProgress 同一发送机制（notifications/progress + _meta.progressToken）
                await server.SendNotificationAsync(
                    "notifications/progress",
                    new ProgressNotificationParams
                    {
                        ProgressToken = token.Value,
                        Progress = new ProgressNotificationValue { Progress = i, Message = $"precheck step {i}/3" },
                    },
                    McpJsonUtilities.DefaultOptions,
                    ct);
            }
        }

        return token is null
            ? "done (request carried no progressToken - notifications skipped)"
            : "done (3 progress notifications sent inline)";
    }

    /// <summary>与主产品 FlashProgress.TryGetToken 同款：_meta.progressToken 允许数字或字符串。</summary>
    private static ProgressToken? TryGetToken(System.Text.Json.Nodes.JsonObject? meta)
    {
        if (meta is null || !meta.TryGetPropertyValue("progressToken", out var node) || node is not System.Text.Json.Nodes.JsonValue value)
            return null;
        try
        {
            if (value.TryGetValue<long>(out var number)) return new ProgressToken(number);
            if (value.TryGetValue<string>(out var text)) return new ProgressToken(text);
        }
        catch { /* 形态不对：当没要进度处理 */ }
        return null;
    }
}
