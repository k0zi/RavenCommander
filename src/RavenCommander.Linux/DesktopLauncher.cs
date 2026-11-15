using System.Diagnostics;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Linux;

/// <summary>Opens files with the desktop's default application (xdg-open), with an argument list and a fixed working directory.</summary>
public static class DesktopLauncher
{
    public static void Open(Location parent, FileName name)
    {
        var target = parent.Child(name);
        if (target.Provider != ProviderId.Local)
            throw new FileSystemException(FileSystemError.NotSupported, "Only local files can be opened with the desktop application yet.");
        if (!name.IsValidUtf8 || target.Segments.Any(s => !s.IsValidUtf8))
            throw new FileSystemException(FileSystemError.NotSupported, $"'{target.DisplayPath}' is not valid UTF-8 and cannot be passed to xdg-open.");
        var psi = new ProcessStartInfo("xdg-open")
        {
            UseShellExecute = false,
            WorkingDirectory = parent.DisplayPath,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add(target.DisplayPath);
        using var _ = Process.Start(psi);
    }
}
