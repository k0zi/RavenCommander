using RavenCommander.Core.Localization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RavenCommander.Core;

namespace RavenCommander.Linux.Terminal;

/// <summary>
/// U03: a pseudo terminal with a child process (a shell). The child is started with posix_spawn into a new
/// session that opens the terminal's slave side, so it becomes the controlling terminal (job control, ^C
/// work); no fork runs managed code. Output is read on a background thread.
/// </summary>
[Requirement("U03")]
public sealed unsafe partial class Pty : IDisposable
{
    private const string Lib = "libc";
    private const int O_RDWR = 0x2, O_NOCTTY = 0x100, O_CLOEXEC = 0x80000;
    private const short POSIX_SPAWN_SETSID = 0x80, POSIX_SPAWN_SETSIGMASK = 0x08, POSIX_SPAWN_SETSIGDEF = 0x04;
    private const nuint TIOCSWINSZ = 0x5414;
    private const int WNOHANG = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize
    {
        public ushort Rows, Cols, X, Y;
    }

    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_openpt(int flags);
    [LibraryImport(Lib, SetLastError = true)] private static partial int grantpt(int fd);
    [LibraryImport(Lib, SetLastError = true)] private static partial int unlockpt(int fd);
    [LibraryImport(Lib, SetLastError = true)] private static partial int ptsname_r(int fd, byte* buf, nint len);
    [LibraryImport(Lib, SetLastError = true)] private static partial int ioctl(int fd, nuint request, WinSize* size);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_init(void* actions);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_destroy(void* actions);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_addopen(void* actions, int fd, byte* path, int flags, uint mode);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_adddup2(void* actions, int fd, int newfd);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_addclose(void* actions, int fd);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawn_file_actions_addchdir_np(void* actions, byte* path);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnattr_init(void* attr);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnattr_destroy(void* attr);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnattr_setflags(void* attr, short flags);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnattr_setsigmask(void* attr, byte* mask);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnattr_setsigdefault(void* attr, byte* mask);
    [LibraryImport(Lib, SetLastError = true)] private static partial int posix_spawnp(int* pid, byte* file, void* actions, void* attr, byte** argv, byte** envp);
    [LibraryImport(Lib, SetLastError = true)] private static partial int waitpid(int pid, int* status, int options);
    [LibraryImport(Lib, SetLastError = true)] private static partial int kill(int pid, int signal);

    private readonly SafeFileHandle _master;
    private readonly FileStream _stream;
    private readonly Thread _reader;
    private int _exited;

    public int ProcessId { get; }

    /// <summary>Output of the child (on the reader thread).</summary>
    public event Action<ReadOnlyMemory<byte>>? Output;
    /// <summary>The child ended (exit status), or the terminal was closed.</summary>
    public event Action<int>? Exited;

    private Pty(SafeFileHandle master, int pid)
    {
        _master = master;
        ProcessId = pid;
        _stream = new FileStream(master, FileAccess.ReadWrite, 1, isAsync: false);
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "pty-reader" };
    }

    /// <summary>Starts <paramref name="program"/> (searched in PATH) in a new terminal of the given size.</summary>
    public static Pty Start(string program, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment,
        int columns, int rows)
    {
        var master = posix_openpt(O_RDWR | O_NOCTTY | O_CLOEXEC);
        if (master < 0)
            throw new IOException($"posix_openpt: {Marshal.GetLastPInvokeErrorMessage()}");
        var handle = new SafeFileHandle(master, ownsHandle: true);
        if (grantpt(master) != 0 || unlockpt(master) != 0)
            throw new IOException($"grantpt/unlockpt: {Marshal.GetLastPInvokeErrorMessage()}");
        var nameBuffer = stackalloc byte[256];
        if (ptsname_r(master, nameBuffer, 256) != 0)
            throw new IOException("ptsname_r failed");
        Resize(master, columns, rows);

        // generous sizes for the opaque glibc structures (80 and 336 bytes on x64/arm64)
        var actions = NativeMemory.AllocZeroed(512);
        var attr = NativeMemory.AllocZeroed(1024);
        var sigset = stackalloc byte[128];
        new Span<byte>(sigset, 128).Clear();
        var allSignals = stackalloc byte[128];
        new Span<byte>(allSignals, 128).Fill(0xFF);
        var pinned = new List<GCHandle>();
        try
        {
            posix_spawn_file_actions_init(actions);
            posix_spawnattr_init(attr);
            // the new session leader opens the slave: it becomes its controlling terminal
            posix_spawnattr_setflags(attr, POSIX_SPAWN_SETSID | POSIX_SPAWN_SETSIGMASK | POSIX_SPAWN_SETSIGDEF);
            posix_spawnattr_setsigmask(attr, sigset);       // nothing blocked
            posix_spawnattr_setsigdefault(attr, allSignals); // default handlers (the runtime ignores some)
            posix_spawn_file_actions_addopen(actions, 0, nameBuffer, O_RDWR, 0);
            posix_spawn_file_actions_adddup2(actions, 0, 1);
            posix_spawn_file_actions_adddup2(actions, 0, 2);
            posix_spawn_file_actions_addclose(actions, master);
            var dir = Encoding.UTF8.GetBytes(workingDirectory + "\0");
            fixed (byte* d = dir)
                posix_spawn_file_actions_addchdir_np(actions, d);

            byte* Pin(string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text + "\0");
                var h = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                pinned.Add(h);
                return (byte*)h.AddrOfPinnedObject();
            }
            var argv = stackalloc byte*[arguments.Count + 2];
            argv[0] = Pin(program);
            for (var i = 0; i < arguments.Count; i++)
                argv[i + 1] = Pin(arguments[i]);
            argv[arguments.Count + 1] = null;
            var env = environment.ToList();
            var envp = stackalloc byte*[env.Count + 1];
            for (var i = 0; i < env.Count; i++)
                envp[i] = Pin($"{env[i].Key}={env[i].Value}");
            envp[env.Count] = null;

            int pid;
            var rc = posix_spawnp(&pid, argv[0], actions, attr, argv, envp);
            if (rc != 0)
                throw new IOException(Loc.F("Cannot start: {0} ({1})", program, Marshal.GetPInvokeErrorMessage(rc)));
            var pty = new Pty(handle, pid);
            pty._reader.Start();
            return pty;
        }
        finally
        {
            posix_spawn_file_actions_destroy(actions);
            posix_spawnattr_destroy(attr);
            NativeMemory.Free(actions);
            NativeMemory.Free(attr);
            foreach (var h in pinned)
                h.Free();
        }
    }

    /// <summary>The environment for a shell in the terminal: the current one with TERM and our marker.</summary>
    public static Dictionary<string, string> ShellEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        env["TERM"] = "xterm-256color";
        env["COLORTERM"] = "truecolor";
        env["RAVENCOMMANDER"] = "1";
        return env;
    }

    private static void Resize(int fd, int columns, int rows)
    {
        var size = new WinSize { Cols = (ushort)Math.Clamp(columns, 2, 1000), Rows = (ushort)Math.Clamp(rows, 2, 1000) };
        ioctl(fd, TIOCSWINSZ, &size);
    }

    public void Resize(int columns, int rows)
    {
        if (!_master.IsClosed)
            Resize((int)_master.DangerousGetHandle(), columns, rows);
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        try
        {
            _stream.Write(data);
            _stream.Flush();
        }
        catch (IOException)
        {
            // the child is gone
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Write(string text) => Write(Encoding.UTF8.GetBytes(text));

    private void ReadLoop()
    {
        var buffer = new byte[16 * 1024];
        while (true)
        {
            int n;
            try
            {
                n = _stream.Read(buffer, 0, buffer.Length);
            }
            catch (IOException)
            {
                break; // EIO: the last process holding the slave side ended
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            if (n <= 0)
                break;
            Output?.Invoke(buffer.AsMemory(0, n).ToArray());
        }
        int status = 0;
        waitpid(ProcessId, &status, 0);
        if (Interlocked.Exchange(ref _exited, 1) == 0)
            Exited?.Invoke((status >> 8) & 0xFF);
    }

    public bool HasExited
    {
        get
        {
            if (Volatile.Read(ref _exited) == 1)
                return true;
            int status;
            return waitpid(ProcessId, &status, WNOHANG) == ProcessId;
        }
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _exited) == 0)
            kill(ProcessId, 1); // SIGHUP, as a closing terminal does
        _stream.Dispose();
    }
}
