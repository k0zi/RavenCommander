using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using RavenCommander.Core;

namespace RavenCommander.Plugins;

/// <summary>A plugin call failed: the plugin reported an error, timed out, crashed, or is disabled after crashing too often.</summary>
public sealed class PluginException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What a plugin told about itself (hello).</summary>
public sealed record PluginInfo(string Name, int Protocol, IReadOnlyList<string> Roles, IReadOnlyList<string> Fields,
    IReadOnlyList<string> Extensions, string DisplayName)
{
    public bool Has(string role) => Roles.Contains(role);
}

/// <summary>
/// Plugins: one plugin in its own host process (JSON lines over stdin/stdout). Every call has a timeout;
/// a hanging or crashed host is killed and started again on the next call, and after
/// <see cref="MaxRestarts"/> crashes within a minute the plugin is disabled. The protocol versions must match.
/// </summary>
[Requirement("M4")]
public sealed class PluginProcess(string hostExecutable, string pluginAssembly) : IDisposable
{
    public const int MaxRestarts = 3;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly Queue<DateTime> _crashes = new();
    private Process? _process;
    private long _nextId;

    public string PluginAssembly { get; } = pluginAssembly;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Starting a host (loading the runtime and the plugin) may take longer than a call.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public PluginInfo? Info { get; private set; }
    public bool IsDisabled { get; private set; }
    public int Starts { get; private set; }

    /// <summary>Raised (on a background thread) when the host died unexpectedly.</summary>
    public event Action<string>? Crashed;

    private async Task<Process> EnsureStartedAsync()
    {
        if (_process is { HasExited: false } running)
            return running;
        await _startGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process is { HasExited: false } again)
                return again;
            if (IsDisabled)
                throw new PluginException(Loc.F("The plugin is disabled because it crashed repeatedly: {0}", Path.GetFileName(PluginAssembly)));
            var psi = HostStartInfo();
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.ArgumentList.Add(PluginAssembly);
            var process = Process.Start(psi) ?? throw new PluginException(Loc.T("Cannot start the plugin host."));
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnExited(process);
            _process = process;
            Starts++;
            _ = Task.Run(() => ReadLoop(process));
            _ = process.StandardError.ReadToEndAsync(); // drained so a chatty plugin cannot block
            var hello = await CallCoreAsync(process, "hello", [], StartTimeout).ConfigureAwait(false) as JsonObject
                ?? throw new PluginException(Loc.T("The plugin did not respond to the handshake."));
            var protocol = hello["protocol"]?.GetValue<int>() ?? 0;
            if (protocol != PluginProtocol.Version)
            {
                Kill(process);
                IsDisabled = true;
                throw new PluginException(Loc.F("The plugin protocol version ({0}) does not match the application’s ({1}).", protocol, PluginProtocol.Version));
            }
            static List<string> Strings(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => x!.GetValue<string>())] : [];
            Info = new PluginInfo(hello["name"]?.GetValue<string>() ?? "?", protocol, Strings(hello["roles"]), Strings(hello["fields"]),
                Strings(hello["extensions"]), hello["displayName"]?.GetValue<string>() ?? "?");
            return process;
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>The host as an apphost next to us, or "dotnet host.dll".</summary>
    private ProcessStartInfo HostStartInfo()
    {
        if (File.Exists(hostExecutable) && !hostExecutable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return new ProcessStartInfo(hostExecutable);
        var dll = hostExecutable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? hostExecutable : hostExecutable + ".dll";
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";
        var psi = new ProcessStartInfo(dotnet);
        psi.ArgumentList.Add(dll);
        return psi;
    }

    private async Task ReadLoop(Process process)
    {
        try
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                JsonNode? response;
                try
                {
                    response = JsonNode.Parse(line);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue; // a plugin printing to stdout: not an answer
                }
                var id = response?["id"]?.GetValue<long>() ?? -1;
                if (!_pending.TryRemove(id, out var waiter))
                    continue;
                if (response?["error"] is { } error)
                    waiter.TrySetException(new PluginException(error.GetValue<string>()));
                else
                    waiter.TrySetResult(response?["result"]?.DeepClone());
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private void OnExited(Process process)
    {
        if (!ReferenceEquals(process, _process))
            return;
        var message = Loc.F("The plugin stopped ({0}, code: {1}).", Path.GetFileName(PluginAssembly), process.ExitCode);
        foreach (var id in _pending.Keys.ToList())
            if (_pending.TryRemove(id, out var waiter))
                waiter.TrySetException(new PluginException(message));
        lock (_crashes)
        {
            var now = DateTime.UtcNow;
            _crashes.Enqueue(now);
            while (_crashes.Count > 0 && now - _crashes.Peek() > TimeSpan.FromMinutes(1))
                _crashes.Dequeue();
            if (_crashes.Count >= MaxRestarts)
                IsDisabled = true;
        }
        Crashed?.Invoke(message);
    }

    private async Task<JsonNode?> CallCoreAsync(Process process, string method, JsonObject parameters, TimeSpan timeout)
    {
        var id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        var request = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
        try
        {
            await process.StandardInput.WriteLineAsync(request.ToJsonString()).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _pending.TryRemove(id, out _);
            throw new PluginException(Loc.T("The plugin host is unavailable."), ex);
        }
        try
        {
            return await waiter.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _pending.TryRemove(id, out _);
            // a hanging plugin is stopped; the next call starts a new host (not the dying one)
            if (ReferenceEquals(Interlocked.CompareExchange(ref _process, null, process), process))
                foreach (var other in _pending.Keys.ToList())
                    if (_pending.TryRemove(other, out var waiter2))
                        waiter2.TrySetException(new PluginException(Loc.T("The plugin was stopped (not responding).")));
            Kill(process);
            throw new PluginException(Loc.P("The plugin did not respond within {0:0} second ({1}); stopped.|The plugin did not respond within {0:0} seconds ({1}); stopped.", timeout.TotalSeconds, timeout.TotalSeconds, method));
        }
    }

    public async Task<JsonNode?> CallAsync(string method, JsonObject? parameters = null)
    {
        var process = await EnsureStartedAsync().ConfigureAwait(false);
        return await CallCoreAsync(process, method, parameters ?? [], Timeout).ConfigureAwait(false);
    }

    public async Task<PluginInfo> HelloAsync()
    {
        await EnsureStartedAsync().ConfigureAwait(false);
        return Info!;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        if (_process is { } p)
        {
            _process = null;
            Kill(p);
            p.Dispose();
        }
    }
}
