using System.Net;
using System.Net.Sockets;
using System.Text;
using Ocdup.Backend;
using Ocdup.Config;

namespace Ocdup.Tests;

/// <summary>
/// 通道闸纪律回归（v0.4.42，round6-plan 批 A2）：ProbeIdleAsync 曾把「拿闸后的判空 return」
/// 放在 try 之外——拿闸与读 _client 之间被并发 Invalidate 命中即永久泄漏 _channelGate 许可，
/// 之后所有 ExecuteAsync 在 WaitAsync 上永久挂死，且被 Timer 外壳 catch 静默吞掉（无日志无
/// SYS，现场只会看到「突然所有命令都不回」）。本文件用假 TCL-RPC 服务端钉死：凡拿到闸的
/// 路径（成功 / 超时失败 / 注入 null），出口必经 finally 归还许可（健康值恒 1）。
/// </summary>
public sealed class ChannelGateDisciplineTests
{
    /// <summary>
    /// 假 TCL-RPC 服务端：收命令（0x1a 定界）→按 responder 应答；responder=null 时只收不应答，
    /// 让客户端的 CommandAsync 吃满 command_timeout（超时失败路径）。
    /// </summary>
    private sealed class TclServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly Func<string, string>? _responder;

        public int Port { get; }

        public TclServer(Func<string, string>? responder)
        {
            _responder = responder;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _ = Task.Run(() => HandleAsync(client));
                }
            }
            catch
            {
                // 关停
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var pending = new List<byte>();
                var buffer = new byte[4096];
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        for (var i = 0; i < read; i++) pending.Add(buffer[i]);

                        if (_responder is null) continue; // 静默：收着不答，喂客户端超时

                        var delimiter = pending.IndexOf(TclRpcClient.Delimiter);
                        while (delimiter >= 0)
                        {
                            var raw = Encoding.UTF8.GetString(pending.Take(delimiter).ToArray());
                            pending.RemoveRange(0, delimiter + 1);

                            var bytes = Encoding.UTF8.GetBytes(_responder(raw));
                            await stream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
                            await stream.WriteAsync(new[] { TclRpcClient.Delimiter }, _cts.Token).ConfigureAwait(false);

                            delimiter = pending.IndexOf(TclRpcClient.Delimiter);
                        }
                    }
                }
                catch
                {
                    // 客户端关连接
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _acceptLoop.ConfigureAwait(false); }
            catch { /* 收尾 */ }
            _cts.Dispose();
        }
    }

    /// <summary>临时 ocd.json 指向假服务端端口 → 经 AcquireCoreAsync 给测试实例附上真实连接。</summary>
    private static async Task<BackendSession> AttachedSessionAsync(int port, int commandTimeoutSeconds)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ocdup-gate-test-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path,
            $$"""{ "host": "127.0.0.1", "port": {{port}}, "command_timeout_seconds": {{commandTimeoutSeconds}} }""");
        var cfg = OcdConfig.LoadFrom(path);
        File.Delete(path);

        var session = BackendSession.CreateForTests();
        await session.AcquireCoreAsync(cfg, startIfNeeded: false, CancellationToken.None).ConfigureAwait(false);
        return session;
    }

    [Fact]
    public async Task HeldGate_NullClient_ReturnsCleanly()
    {
        // 注入复现「拿闸后被并发作废」：探测体收到 null 必须干净早退——修前这个 return
        // 落在 finally 之外，许可泄漏一次即全后端永久挂死
        var session = BackendSession.CreateForTests();

        await session.ProbeHeldGateAsync(null);

        Assert.Equal(1, session.ChannelGateCountForTests);
    }

    [Fact]
    public async Task FreshSession_NotConnected_DoesNotTakeGate()
    {
        // 未连接不进探测：闸不能被空闲路径白拿白还（让路语义只属于「拿过闸」的路径）
        var session = BackendSession.CreateForTests();

        await session.ProbeIdleOnceAsync();

        Assert.Equal(1, session.ChannelGateCountForTests);
    }

    [Fact]
    public async Task ProbeSuccess_ReleasesGate()
    {
        await using var server = new TclServer(_ => "openocd dummy for tests");
        var session = await AttachedSessionAsync(server.Port, commandTimeoutSeconds: 5);
        Assert.True(session.ChannelState.Connected);

        session.RewindChannelActivityForTests(TimeSpan.FromSeconds(31)); // 越过 30s 空闲阈值
        await session.ProbeIdleOnceAsync();

        Assert.Equal(1, session.ChannelGateCountForTests);
        Assert.True(session.ChannelState.Connected); // 探测成功，连接保留
    }

    [Fact]
    public async Task ProbeTimeout_ReleasesGateAndDropsClient()
    {
        await using var server = new TclServer(responder: null); // 静默：吃满 command_timeout
        var session = await AttachedSessionAsync(server.Port, commandTimeoutSeconds: 1);
        Assert.True(session.ChannelState.Connected);

        session.RewindChannelActivityForTests(TimeSpan.FromSeconds(31));
        await session.ProbeIdleOnceAsync();

        // 本批回归的核心：失败路径的许可也必经 finally 归位；死连接被定向失效丢弃
        Assert.Equal(1, session.ChannelGateCountForTests);
        Assert.False(session.ChannelState.Connected);
    }
}
