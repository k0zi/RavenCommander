using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Linux.FileSystem;

/// <summary>Directory watch on top of <see cref="FileSystemWatcher"/> (inotify). Overflow asks for a full reload.</summary>
internal sealed class LocalDirectoryWatch : IDirectoryWatch
{
    private readonly FileSystemWatcher _watcher;

    public LocalDirectoryWatch(string path)
    {
        _watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = false,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
                           | NotifyFilters.LastWrite | NotifyFilters.Attributes | NotifyFilters.Security,
        };
        _watcher.Created += OnChange;
        _watcher.Deleted += OnChange;
        _watcher.Changed += OnChange;
        _watcher.Renamed += (_, e) => Raise(new WatchChange(false, NameOf(e.Name)));
        Exception? startError = null;
        void OnStartError(object? sender, ErrorEventArgs e) => startError ??= e.GetException();
        _watcher.Error += OnStartError;
        _watcher.EnableRaisingEvents = true;
        _watcher.Error -= OnStartError;
        if (startError != null)
        {
            // e.g. the user's inotify watch limit is exhausted: no watch rather than a silent one
            _watcher.Dispose();
            throw new IOException(startError.Message, startError);
        }
        _watcher.Error += (_, _) => Raise(new WatchChange(true, null));
    }

    public event Action<WatchChange>? Changed;

    private void OnChange(object sender, FileSystemEventArgs e) => Raise(new WatchChange(false, NameOf(e.Name)));

    private static FileName? NameOf(string? name) =>
        string.IsNullOrEmpty(name) || name.Contains('/') ? null : FileName.FromString(name);

    private void Raise(WatchChange change) => Changed?.Invoke(change);

    public void Dispose() => _watcher.Dispose();
}
