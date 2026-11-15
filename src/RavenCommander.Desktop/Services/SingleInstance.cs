using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RavenCommander.Core;

namespace RavenCommander.Desktop.Services;

/// <summary>
/// U05: one window per user. A second start sends its places over a Unix socket in $XDG_RUNTIME_DIR to the
/// running instance (which opens them in new tabs) and ends. A socket left behind by a crash is replaced.
/// </summary>
[Requirement("U05")]
public sealed class SingleInstance : IDisposable
{
    private readonly string _path;
    private Socket? _listener;
    private CancellationTokenSource? _cts;

    public SingleInstance(string? path = null) => _path = path ?? DefaultPath();

    public static string DefaultPath()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtime) || !Directory.Exists(runtime))
            runtime = Path.GetTempPath();
        return Path.Combine(runtime, $"ravencommander-{Environment.UserName}.sock");
    }

    /// <summary>Hands the places to a running instance; false when there is none (this start becomes the instance).</summary>
    public bool TryForward(IReadOnlyList<string> paths)
    {
        if (!File.Exists(_path))
            return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(_path));
            socket.Send(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(paths.ToArray(), StringArrayJson.Default.StringArray) + "\n"));
            var buffer = new byte[16];
            socket.ReceiveTimeout = 3000;
            return socket.Receive(buffer) > 0;
        }
        catch (SocketException)
        {
            File.Delete(_path); // nobody listens: a socket left behind
            return false;
        }
    }

    /// <summary>Starts listening; <paramref name="received"/> runs for every forwarded start.</summary>
    public void Listen(Action<IReadOnlyList<string>> received)
    {
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(_path));
            File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite); // only this user may talk to it
            _listener.Listen(4);
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException)
        {
            _listener?.Dispose();
            _listener = null;
            return; // no single instance mode then
        }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var client = await _listener.AcceptAsync(ct);
                    var buffer = new byte[64 * 1024];
                    var n = await client.ReceiveAsync(buffer, ct);
                    var text = Encoding.UTF8.GetString(buffer, 0, n).Trim();
                    var paths = JsonSerializer.Deserialize(text, StringArrayJson.Default.StringArray) ?? [];
                    await client.SendAsync("ok\n"u8.ToArray(), ct);
                    received(paths);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is SocketException or JsonException)
                {
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _listener?.Dispose();
        if (_listener != null && File.Exists(_path))
            File.Delete(_path);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
internal sealed partial class StringArrayJson : System.Text.Json.Serialization.JsonSerializerContext;
