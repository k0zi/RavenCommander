using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Linux.Tests;

public sealed class PlatformTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-plat-").FullName;

    public void Dispose()
    {
        foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            File.SetUnixFileMode(d, (UnixFileMode)0x1ED);
        Directory.Delete(_root, recursive: true);
    }

    [Fact, Requirement("P02")]
    public void Mountinfo_keeps_real_volumes_and_unescapes_paths()
    {
        string[] lines =
        [
            "22 1 259:2 / / rw,relatime shared:1 - ext4 /dev/nvme0n1p2 rw",
            "23 22 0:21 / /proc rw shared:12 - proc proc rw",
            "24 22 0:22 / /sys rw shared:2 - sysfs sysfs rw",
            "25 22 0:5 / /dev rw shared:2 - devtmpfs udev rw",
            "40 22 0:35 / /tmp rw shared:20 - tmpfs tmpfs rw",
            "41 22 7:1 / /snap/core/1 ro shared:21 - squashfs /dev/loop1 ro",
            "42 22 8:17 / /run/media/me/My\\040Disk rw shared:30 - vfat /dev/sdb1 rw",
            "43 22 0:50 / /run/user/1000/doc rw shared:31 - fuse.portal portal rw",
            "44 22 0:51 / /run/user/1000/gvfs rw shared:32 - fuse.gvfsd-fuse gvfsd-fuse rw",
            "45 22 0:52 / /mnt/nas rw shared:33 - cifs //nas/share rw",
        ];
        var mounts = MountTable.Parse(lines);
        Assert.Equal(["/", "/mnt/nas", "/run/media/me/My Disk", "/tmp"], mounts.Select(m => m.MountPoint));
        Assert.Equal("cifs", mounts.Single(m => m.MountPoint == "/mnt/nas").FileSystemType);
        Assert.NotEmpty(MountTable.Read()); // the real table has at least "/"
    }

    [Fact, Requirement("F05")]
    public void User_directory_maps_names_and_numbers()
    {
        var users = new UserDirectory(["root:x:0:0:root:/root:/bin/bash", "me:x:1000:1000::/home/me:/bin/sh"], ["wheel:x:10:me"]);
        Assert.Equal("me", users.UserName(1000));
        Assert.Equal("4242", users.UserName(4242));
        Assert.Equal(1000u, users.FindUser("me"));
        Assert.Equal(77u, users.FindUser("77"));
        Assert.Null(users.FindUser("nobody-here"));
        Assert.Equal("wheel", users.GroupName(10));
    }

    [Fact, Requirement("F05")]
    public async Task Recursive_attribute_change_keeps_each_items_other_bits_and_sets_times()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, "d", "s"));
        var f = Path.Combine(_root, "d", "s", "f");
        File.WriteAllText(f, "");
        File.SetUnixFileMode(f, (UnixFileMode)0x1A4); // 0644
        File.CreateSymbolicLink(Path.Combine(_root, "d", "lnk"), "s/f");
        File.SetUnixFileMode(Path.Combine(_root, "d"), (UnixFileMode)0x1ED);      // 0755
        File.SetUnixFileMode(Path.Combine(_root, "d", "s"), (UnixFileMode)0x1ED); // 0755
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var ops = new FileOperations(providers);
        var when = new DateTimeOffset(2022, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var change = new AttributeChange { ModeSet = 0x10, ModeClear = 0x4 | 0x1, Modified = when, Recursive = true, ModeOnDirectories = false };
        var (job, report) = ops.Enqueue(new JobEngine(), "attr",
            OperationPlan.ChangeAttributes([new FileRef(Location.LocalFromPath(_root), FileName.FromString("d"))], change));
        var r = await report.WaitAsync(TimeSpan.FromSeconds(20), ct);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(r.Failures);
        Assert.Equal((UnixFileMode)0x1B0, File.GetUnixFileMode(f));                         // 0644 → 0660
        Assert.Equal((UnixFileMode)0x1F8, File.GetUnixFileMode(Path.Combine(_root, "d")));      // top dir: 0755 → 0770
        Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(Path.Combine(_root, "d", "s"))); // subdirectory untouched
        Assert.Equal(when.UtcDateTime, File.GetLastWriteTimeUtc(f));
        Assert.Equal("s/f", new FileInfo(Path.Combine(_root, "d", "lnk")).LinkTarget);
    }
}
