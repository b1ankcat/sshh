using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SshTunnels.Models;
using SshTunnels.Services;

var scenario = args.Length > 0 ? args[0] : "local-key";
var keyPath = Environment.GetEnvironmentVariable("SSHH_KEY")
    ?? Path.Combine(Path.GetTempPath(), "sshh_test_ed25519");
var sshHost = Environment.GetEnvironmentVariable("SSHH_TEST_HOST") ?? "127.0.0.1";
var remoteHost = Environment.GetEnvironmentVariable("SSHH_WSL_IP") ?? sshHost;
var testUser = Environment.GetEnvironmentVariable("SSHH_TEST_USER") ?? "sshtest";
var testPassword = Environment.GetEnvironmentVariable("SSHH_TEST_PASSWORD") ?? "TestPass123!";
var totpPassword = Environment.GetEnvironmentVariable("SSHH_TOTP_PASSWORD") ?? "TotpPass123!";
var totpSecret = Environment.GetEnvironmentVariable("SSHH_TOTP_SECRET") ?? "JBSWY3DPEHPK3PXP";

var dir = Path.Combine(Path.GetTempPath(), "sshh-runtime-probe");
Directory.CreateDirectory(dir);
var knownHostsPath = Path.Combine(dir, "known_hosts.json");
if (scenario == "totp-pass")
{
    // TOTP 测试服务器每次启动都会生成新的主机密钥，先清掉旧记录。
    File.Delete(knownHostsPath);
}

var knownHosts = new KnownHostsStore(knownHostsPath);
var settings = new AppSettings { AutoTrustNewHostKeys = true };

var config = new TunnelConfig
{
    Name = scenario,
    Host = sshHost,
    Port = 2222,
    Username = testUser,
    AutoReconnect = false,
    KeepAliveSeconds = 30,
};

switch (scenario)
{
    case "local-key":
        config.AuthMode = AuthMode.PublicKey;
        config.PrivateKeyPath = keyPath;
        config.ForwardKind = ForwardKind.Local;
        config.LocalBindPort = 18081;
        config.TargetHost = "127.0.0.1";
        config.TargetPort = 18080;
        break;
    case "reconnect-key":
        config.Host = remoteHost;
        config.AuthMode = AuthMode.PublicKey;
        config.PrivateKeyPath = keyPath;
        config.ForwardKind = ForwardKind.Local;
        config.LocalBindPort = 18086;
        config.TargetHost = "127.0.0.1";
        config.TargetPort = 18080;
        config.AutoReconnect = true;
        config.ReconnectDelaySeconds = 1;
        break;
    case "local-pass":
        config.AuthMode = AuthMode.Password;
        config.Password = testPassword;
        config.ForwardKind = ForwardKind.Local;
        config.LocalBindPort = 18081;
        config.TargetHost = "127.0.0.1";
        config.TargetPort = 18080;
        break;
    case "dynamic-pass":
        config.AuthMode = AuthMode.Password;
        config.Password = testPassword;
        config.ForwardKind = ForwardKind.Dynamic;
        config.LocalBindPort = 18082;
        break;
    case "totp-pass":
        config.Port = 2223;
        config.AuthMode = AuthMode.PasswordAndTotp;
        config.Password = totpPassword;
        config.TotpSecret = totpSecret;
        config.ForwardKind = ForwardKind.Dynamic;
        config.LocalBindPort = 18085;
        break;
    case "remote-key":
    case "remote-raw":
        config.AuthMode = AuthMode.PublicKey;
        config.PrivateKeyPath = keyPath;
        config.ForwardKind = ForwardKind.Remote;
        config.RemoteBindAddress = "0.0.0.0";
        config.RemoteBindPort = 18083;
        config.TargetHost = "127.0.0.1";
        config.TargetPort = 18084;
        break;
    default:
        Console.WriteLine($"unknown scenario {scenario}");
        return 2;
}

using var localTargetCts = new CancellationTokenSource();
TcpListener? localTarget = null;
if (scenario is "remote-key" or "remote-raw")
{
    localTarget = new TcpListener(IPAddress.Loopback, 18084);
    localTarget.Start();
    _ = Task.Run(() => ServeHttpAsync(localTarget, localTargetCts.Token));
    Console.WriteLine("LOCAL_TARGET_READY 127.0.0.1:18084");
}

if (scenario == "remote-raw")
{
    try
    {
        var keyFile = new Renci.SshNet.PrivateKeyFile(keyPath);
        var ci = new Renci.SshNet.ConnectionInfo(
            sshHost, 2222, testUser,
            new Renci.SshNet.PrivateKeyAuthenticationMethod(testUser, keyFile))
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        using var client = new Renci.SshNet.SshClient(ci);
        client.HostKeyReceived += (_, e) => e.CanTrust = true;
        Console.WriteLine("RAW_CONNECT");
        client.Connect();
        Console.WriteLine("RAW_CONNECTED");
        var fp = new Renci.SshNet.ForwardedPortRemote(IPAddress.Any, 18083, IPAddress.Loopback, 18084);
        Console.WriteLine($"RAW_PORT bound={fp.BoundHost}/{fp.BoundPort} target={fp.Host}/{fp.Port}");
        client.AddForwardedPort(fp);
        Console.WriteLine("RAW_START");
        fp.Start();
        Console.WriteLine("RAW_STARTED");
        Console.Write("REMOTE_HTTP_BEGIN ");
        Console.WriteLine(await HttpGetAsync(remoteHost, 18083, "127.0.0.1"));
        fp.Stop();
        client.Disconnect();
        return 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine("RAW_FAILED " + ex);
        return 4;
    }
}

using var runtime = new TunnelRuntime(config, knownHosts, settings);
runtime.StateChanged += r =>
{
    Console.WriteLine($"STATE {r.State} | {r.StatusText} | err={r.LastError}");
};

runtime.Connect();
var deadline = DateTime.UtcNow.AddSeconds(25);
while (DateTime.UtcNow < deadline && runtime.State is not (TunnelState.Connected or TunnelState.Faulted))
{
    await Task.Delay(200);
}

if (runtime.State != TunnelState.Connected)
{
    Console.WriteLine($"CONNECT_FAILED {runtime.State} {runtime.LastError}");
    return 2;
}

Console.WriteLine($"CONNECTED {runtime.ForwardSummary}");
await Task.Delay(500);

if (scenario == "reconnect-key")
{
    Console.WriteLine("RECONNECT_READY");
    var sawDrop = false;
    var reconnected = false;
    var deadline2 = DateTime.UtcNow.AddSeconds(45);
    while (DateTime.UtcNow < deadline2)
    {
        await Task.Delay(200);
        if (runtime.State is TunnelState.Reconnecting or TunnelState.Connecting)
        {
            sawDrop = true;
        }

        if (sawDrop && runtime.State == TunnelState.Connected)
        {
            reconnected = true;
            break;
        }
    }

    if (!reconnected)
    {
        Console.WriteLine($"RECONNECT_FAILED state={runtime.State} err={runtime.LastError}");
        await runtime.DisconnectAsync();
        return 5;
    }

    Console.WriteLine("RECONNECTED");
    await Task.Delay(500);
}

try
{
    switch (scenario)
    {
        case "local-key":
        case "local-pass":
        case "reconnect-key":
            Console.WriteLine("HTTP_BEGIN");
            Console.WriteLine(await HttpGetAsync("127.0.0.1", scenario == "reconnect-key" ? 18086 : 18081, "127.0.0.1"));
            break;
        case "dynamic-pass":
            Console.WriteLine("SOCKS_BEGIN");
            Console.WriteLine(await SocksGetAsync("127.0.0.1", 18082, "127.0.0.1", 18080));
            break;
        case "remote-key":
            Console.WriteLine("REMOTE_BEGIN");
            Console.WriteLine(await HttpGetAsync(remoteHost, 18083, "127.0.0.1"));
            break;
    }
}
catch (Exception ex)
{
    Console.WriteLine($"PROBE_FAILED {ex.GetType().Name}: {ex.Message}");
    await runtime.DisconnectAsync();
    return 3;
}

await runtime.DisconnectAsync();
Console.WriteLine("DONE");
return 0;

static async Task ServeHttpAsync(TcpListener listener, CancellationToken ct)
{
    while (!ct.IsCancellationRequested)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer, ct);
            const string body = "REMOTE_FORWARD_OK\n";
            var response = $"HTTP/1.0 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        }
        catch (OperationCanceledException)
        {
            break;
        }
        catch
        {
            // 测试服务器忽略单次连接错误。
        }
    }
}

static async Task<string> HttpGetAsync(string host, int port, string requestHost)
{
    using var client = new TcpClient();
    await client.ConnectAsync(host, port);
    using var stream = client.GetStream();
    var request = $"GET / HTTP/1.1\r\nHost: {requestHost}\r\nConnection: close\r\n\r\n";
    await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
    using var ms = new MemoryStream();
    await stream.CopyToAsync(ms);
    var text = Encoding.UTF8.GetString(ms.ToArray());
    var bodyIdx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
    var status = text.Split('\n')[0].Trim();
    var body = bodyIdx >= 0 ? text[(bodyIdx + 4)..].Trim() : text.Trim();
    return $"{status} | {body}";
}

static async Task<string> SocksGetAsync(string proxyHost, int proxyPort, string targetHost, int targetPort)
{
    using var client = new TcpClient();
    await client.ConnectAsync(proxyHost, proxyPort);
    using var stream = client.GetStream();

    await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 });
    var greet = new byte[2];
    await stream.ReadExactlyAsync(greet);
    if (greet[0] != 0x05 || greet[1] != 0x00)
    {
        return $"SOCKS_GREET_FAILED {greet[0]} {greet[1]}";
    }

    var addr = IPAddress.Parse(targetHost).GetAddressBytes();
    var portBytes = new[] { (byte)(targetPort >> 8), (byte)(targetPort & 0xFF) };
    var req = new byte[] { 0x05, 0x01, 0x00, 0x01 }.Concat(addr).Concat(portBytes).ToArray();
    await stream.WriteAsync(req);

    var reply = new byte[10];
    await stream.ReadExactlyAsync(reply);
    if (reply[1] != 0x00)
    {
        return $"SOCKS_CONNECT_FAILED {reply[1]}";
    }

    await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {targetHost}\r\nConnection: close\r\n\r\n"));
    using var ms = new MemoryStream();
    await stream.CopyToAsync(ms);
    var text = Encoding.UTF8.GetString(ms.ToArray());
    var idx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
    var status = text.Split('\n')[0].Trim();
    var body = idx >= 0 ? text[(idx + 4)..].Trim() : text.Trim();
    return $"{status} | {body}";
}
