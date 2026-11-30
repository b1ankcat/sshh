using System.Buffers;
using System.Net.Sockets;

namespace SshTunnels.Services;

/// <summary>
/// 通配地址监听中继。
/// SSH.NET 的本地转发（<c>ForwardedPortLocal</c> / <c>ForwardedPortDynamic</c>）在启动时会对绑定地址
/// 调用 <c>Dns.GetHostAddresses</c>，而 .NET 拒绝对 <c>0.0.0.0</c> / <c>::</c> 做名字解析
/// （"IPv4 address 0.0.0.0 and IPv6 address :: are not valid IP addresses for this operation"），
/// 所以它没法直接监听所有网卡。本类自己监听通配地址，把每条连接原样中转给 SSH.NET 绑在
/// <c>127.0.0.1</c> 上的临时端口，从而得到与 <c>0.0.0.0</c> / <c>::</c> 一致的语义。
/// </summary>
internal sealed class WildcardForwardRelay : IDisposable
{
    private const int BufferSize = 16 * 1024;
    private const int Backlog = 128;

    private readonly IPAddress _listenAddress;
    private readonly int _listenPort;
    private readonly IPEndPoint _upstream;
    private readonly CancellationTokenSource _cts = new();

    private Socket? _listener;
    private Task? _acceptLoop;
    private bool _disposed;

    public WildcardForwardRelay(IPAddress listenAddress, int listenPort, IPEndPoint upstream)
    {
        _listenAddress = listenAddress;
        _listenPort = listenPort;
        _upstream = upstream;
    }

    /// <summary>开始监听。绑定失败（端口被占用等）时抛出 <see cref="SocketException"/>。</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var listener = new Socket(_listenAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (_listenAddress.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // 与在 Windows 上直接绑定 "::" 的行为保持一致：同时接受 IPv4 映射地址。
                listener.DualMode = true;
            }

            listener.Bind(new IPEndPoint(_listenAddress, _listenPort));
            listener.Listen(Backlog);
        }
        catch
        {
            listener.Dispose();
            throw;
        }

        _listener = listener;
        var token = _cts.Token;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, token), CancellationToken.None);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try { _cts.Cancel(); } catch { }
        try { _listener?.Dispose(); } catch { }

        try { _acceptLoop?.Wait(TimeSpan.FromSeconds(2)); } catch { }

        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                Log.Warn($"[中继 {_listenAddress}:{_listenPort}] 接受连接失败：{ex.Message}");

                try
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            // 单条连接独立处理，失败不影响后续连接。
            _ = HandleAsync(client, ct);
        }
    }

    private async Task HandleAsync(Socket client, CancellationToken ct)
    {
        using (client)
        {
            Socket? upstream = null;
            try
            {
                upstream = new Socket(_upstream.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                await upstream.ConnectAsync(_upstream, ct).ConfigureAwait(false);

                using var clientStream = new NetworkStream(client, ownsSocket: false);
                using var upstreamStream = new NetworkStream(upstream, ownsSocket: false);

                var uplink = PumpAsync(clientStream, upstreamStream, ct);
                var downlink = PumpAsync(upstreamStream, clientStream, ct);

                await Task.WhenAll(uplink, downlink).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException or IOException)
            {
                // SSH.NET 的临时端口已关闭（隧道断开）或中继停止，丢弃这条连接即可。
            }
            finally
            {
                try { upstream?.Dispose(); } catch { }
            }
        }
    }

    private static async Task PumpAsync(NetworkStream from, NetworkStream to, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // 任一端关闭或中继停止。
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);

            // 半关闭：一侧读完（EOF）后通知另一侧不再有数据，保留反向传输。
            try { to.Socket.Shutdown(SocketShutdown.Send); } catch { }
        }
    }
}
