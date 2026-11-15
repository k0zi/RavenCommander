using RavenCommander.Core;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Linux.Tests;

public sealed class DesktopAppsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-xdg-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private void Put(string content, params string[] parts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(parts))!);
        File.WriteAllText(P(parts), content);
    }

    private static string Desktop(string name, string exec, string mimes, bool terminal = false) =>
        $"[Desktop Entry]\nType=Application\nName={name}\nExec={exec}\nMimeType={mimes}\nTerminal={(terminal ? "true" : "false")}\n[Desktop Action new]\nName=Ignored\n";

    [Fact, Requirement("F10")]
    public void Associations_follow_mimeapps_list_and_can_be_changed()
    {
        Put("50:text/plain:*.txt\n50:text/x-csrc:*.c\n60:application/x-compressed-tar:*.tar.gz\n50:application/gzip:*.gz\n", "sys", "mime", "globs2");
        Put(Desktop("Gedit", "gedit %U", "text/plain;"), "sys", "applications", "org.gnome.gedit.desktop");
        Put(Desktop("Vim", "vim %F", "text/plain;text/x-csrc;", terminal: true), "sys", "applications", "vim.desktop");
        Put(Desktop("Archiver", "\"/opt/my app/arch\" --open %f", "application/x-compressed-tar;"), "user", "applications", "arch.desktop");
        Put("[Desktop Entry]\nType=Application\nName=Gone\nExec=x\nHidden=true\n", "user", "applications", "vim.desktop"); // hides the system one
        Put("[Default Applications]\ntext/plain=org.gnome.gedit.desktop;\n[Added Associations]\ntext/x-csrc=org.gnome.gedit.desktop;\n", "config", "mimeapps.list");
        var apps = new DesktopApps([P("user"), P("sys")], P("config"), []);

        Assert.Equal("application/x-compressed-tar", apps.MimeTypeOf("a.tar.gz")); // weight, then the longer glob
        Assert.Equal("text/plain", apps.MimeTypeOf("README.TXT"));
        Assert.Equal("inode/directory", apps.MimeTypeOf("x", isDirectory: true));
        Assert.Equal("Gedit", apps.DefaultFor("text/plain")!.Name);
        Assert.DoesNotContain(apps.Applications, a => a.Id == "vim.desktop");
        Assert.Equal(["Gedit"], apps.AppsFor("text/x-csrc").Select(a => a.Name));

        var archiver = Assert.Single(apps.AppsFor("application/x-compressed-tar"));
        Assert.Equal(["/opt/my app/arch", "--open", "/tmp/a b.tar.gz"], DesktopApps.ExpandExec(archiver, ["/tmp/a b.tar.gz"]));
        Assert.Equal(["gedit", "file:///tmp/x%20y.txt", "file:///tmp/z.txt"], DesktopApps.ExpandExec(apps.DefaultFor("text/plain")!, ["/tmp/x y.txt", "/tmp/z.txt"]));

        apps.SetDefault("application/gzip", archiver);
        var text = File.ReadAllText(P("config", "mimeapps.list"));
        Assert.Contains("application/gzip=arch.desktop;", text, StringComparison.Ordinal);
        Assert.Contains("[Added Associations]", text, StringComparison.Ordinal);
        Assert.Equal("Archiver", new DesktopApps([P("user"), P("sys")], P("config"), []).DefaultFor("application/gzip")!.Name);
    }

    [Fact, Requirement("F10")]
    public void Exec_quoting_and_field_codes()
    {
        Assert.Equal(["sh", "-c", "echo \"hi\" $x", "%"], DesktopApps.SplitExec("sh -c \"echo \\\"hi\\\" \\$x\" %%").Select(s => s == "%%" ? "%" : s));
        var app = new DesktopApp("a.desktop", "App", "app --name=%c --icon %i %k", [], false, "/usr/share/applications/a.desktop");
        Assert.Equal(["app", "--name=App", "--icon", "/usr/share/applications/a.desktop", "/f"], DesktopApps.ExpandExec(app, ["/f"]));
    }
}
