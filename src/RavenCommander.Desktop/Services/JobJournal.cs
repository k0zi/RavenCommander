using System.Globalization;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;

namespace RavenCommander.Desktop.Services;

/// <summary>A persisted copy, move or delete (paths as base64 raw bytes); <see cref="Pid"/> is the process that ran it.</summary>
public sealed record JournalEntry(
    string Title,
    OperationKind Kind,
    List<string> Sources64,
    string? Target64,
    string? TargetName64,
    string? NameMask,
    bool UseTrash,
    bool PreserveMode,
    bool PreserveTimes,
    ConflictChoice? Conflicts,
    int Pid);

/// <summary>A job that did not finish because the program ended.</summary>
public sealed record InterruptedJob(string Id, string Title, OperationPlan Plan);

/// <summary>
/// F03: every running copy, move and delete is written to $XDG_STATE_HOME/RavenCommander/jobs and removed
/// when it ends; what remains after a crash or a forced exit can be resumed at the next start.
/// </summary>
[Requirement("F03")]
public sealed class JobJournal(string directory)
{
    public string Directory { get; } = directory;

    public static string DefaultDirectory()
    {
        var state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrEmpty(state) || !Path.IsPathRooted(state))
            state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return Path.Combine(state, "RavenCommander", "jobs");
    }

    /// <summary>Records a starting job; returns its id, or null when the plan cannot be resumed (attributes, non-local paths).</summary>
    public string? Save(OperationPlan plan, string title, int? pid = null)
    {
        if (plan.Kind == OperationKind.Attributes || plan.Sources.Any(s => s.Parent.Provider != ProviderId.Local)
            || plan.TargetDirectory is { Provider: var p } && p != ProviderId.Local)
            return null;
        var entry = new JournalEntry(
            title,
            plan.Kind,
            [.. plan.Sources.Select(s => B64(s.AsLocation()))],
            plan.TargetDirectory is { } t ? B64(t) : null,
            plan.TargetName is { } n ? Convert.ToBase64String(n.Bytes.ToArray()) : null,
            plan.NameMask,
            plan.Options.UseTrash,
            plan.Options.PreserveMode,
            plan.Options.PreserveTimes,
            plan.Options.Conflicts,
            pid ?? Environment.ProcessId);
        var id = string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}");
        try
        {
            SettingsStore.Write(PathOf(id), entry, SettingsJson.Default.JournalEntry);
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // without a journal the job still runs
        }
    }

    public void Remove(string id)
    {
        try
        {
            File.Delete(PathOf(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Jobs of processes that no longer run, as resumable plans (see <see cref="OperationOptions.Resume"/>).</summary>
    public IReadOnlyList<InterruptedJob> LoadInterrupted()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        var result = new List<InterruptedJob>();
        foreach (var file in System.IO.Directory.GetFiles(Directory, "*.json").Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (SettingsStore.Read(file, SettingsJson.Default.JournalEntry) is not { } e)
            {
                Remove(id);
                continue;
            }
            if (IsRunning(e.Pid))
                continue; // another instance is still working on it
            var plan = ToPlan(e);
            if (plan is null)
                Remove(id);
            else
                result.Add(new InterruptedJob(id, e.Title, plan));
        }
        return result;
    }

    private static OperationPlan? ToPlan(JournalEntry e)
    {
        var sources = new List<FileRef>();
        foreach (var s in e.Sources64)
        {
            var l = Location.LocalFromPathBytes(Convert.FromBase64String(s));
            if (l.Parent is not { } parent || l.Name is not { } name)
                return null;
            sources.Add(new FileRef(parent, name));
        }
        if (sources.Count == 0)
            return null;
        var options = new OperationOptions
        {
            Conflicts = e.Conflicts,
            PreserveMode = e.PreserveMode,
            PreserveTimes = e.PreserveTimes,
            UseTrash = e.UseTrash,
            Resume = true,
        };
        return new OperationPlan
        {
            Kind = e.Kind,
            Sources = sources,
            TargetDirectory = e.Target64 is { } t ? Location.LocalFromPathBytes(Convert.FromBase64String(t)) : null,
            TargetName = e.TargetName64 is { } n ? FileName.FromBytes(Convert.FromBase64String(n)) : null,
            NameMask = e.NameMask,
            Options = options,
        };
    }

    private static bool IsRunning(int pid)
    {
        if (pid == Environment.ProcessId)
            return true;
        try
        {
            return File.ReadAllText($"/proc/{pid}/cmdline").Contains("RavenCommander", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string PathOf(string id) => Path.Combine(Directory, id + ".json");

    private static string B64(Location l) => Convert.ToBase64String(l.ToPathBytes());
}
