using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Terminal;
using RavenCommander.Linux.Terminal;

namespace RavenCommander.Linux.Tests;

public sealed class PtyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WaitFor(Func<bool> condition, int ms = 10000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > ms)
                throw new TimeoutException();
            await Task.Delay(20, Ct);
        }
    }

    [Fact, Requirement("U03")]
    public async Task A_shell_runs_in_a_real_terminal_with_job_control_and_size()
    {
        var screen = new VtScreen(80, 24);
        var gate = new object();
        using var pty = Pty.Start("/bin/sh", [], "/tmp", Pty.ShellEnvironment(), 80, 24);
        pty.Output += data =>
        {
            lock (gate)
                screen.Feed(data.Span);
        };
        screen.Reply += r => pty.Write(r);
        pty.Write("tty; stty size; echo $((6*7)); pwd\n");
        await WaitFor(() =>
        {
            lock (gate)
                return screen.Text.Contains("42", StringComparison.Ordinal) && screen.Text.Contains("/tmp", StringComparison.Ordinal);
        });
        string text;
        lock (gate)
            text = screen.Text;
        Assert.Contains("/dev/pts/", text, StringComparison.Ordinal);
        Assert.Contains("24 80", text, StringComparison.Ordinal);

        pty.Resize(100, 30);
        pty.Write("stty size\n");
        await WaitFor(() =>
        {
            lock (gate)
                return screen.Text.Contains("30 100", StringComparison.Ordinal);
        });

        // ^C interrupts the foreground process (it is our controlling terminal)
        pty.Write("sleep 30; echo after\n");
        await Task.Delay(300, Ct);
        pty.Write("\x03");
        pty.Write("echo interrupted-ok\n");
        await WaitFor(() =>
        {
            lock (gate)
                return screen.Text.Contains("interrupted-ok", StringComparison.Ordinal) && !screen.Text.Contains("\nafter", StringComparison.Ordinal);
        });

        var exited = new TaskCompletionSource<int>();
        pty.Exited += code => exited.TrySetResult(code);
        pty.Write("exit 3\n");
        Assert.Equal(3, await exited.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact, Requirement("U03")]
    public async Task Bash_reports_its_directory_through_osc_7()
    {
        if (!File.Exists("/bin/bash"))
        {
            Assert.Skip("bash is not installed.");
            return;
        }
        var screen = new VtScreen(80, 24);
        string? directory = null;
        screen.DirectoryChanged += d => directory = d;
        var env = Pty.ShellEnvironment();
        env["PROMPT_COMMAND"] = ShellIntegration.BashPromptCommand;
        using var pty = Pty.Start("/bin/bash", ["--norc", "--noprofile", "-i"], "/", env, 80, 24);
        pty.Output += data => screen.Feed(data.Span);
        pty.Write("cd /tmp\n");
        await WaitFor(() => directory == "/tmp");
    }

    [Theory, Requirement("U03")]
    [InlineData("zsh")]
    [InlineData("fish")]
    public async Task Zsh_and_fish_report_their_directory_through_osc_7(string name)
    {
        var shell = new[] { "/usr/bin/" + name, "/bin/" + name }.FirstOrDefault(File.Exists);
        if (shell is null)
        {
            Assert.Skip($"{name} is not installed.");
            return;
        }
        var home = Directory.CreateTempSubdirectory("rc-shell-").FullName;
        try
        {
            // the user's own startup file still runs
            File.WriteAllText(Path.Combine(home, ".zshrc"), "PS1='$ '\nexport RC_USER_RC=1\n");
            var launch = ShellIntegration.Prepare(shell, Path.Combine(home, "rc"));
            launch.Environment["HOME"] = home;
            launch.Environment["XDG_CONFIG_HOME"] = Path.Combine(home, ".config");
            launch.Environment.Remove("ZDOTDIR");
            launch.Environment.Remove("RC_USER_ZDOTDIR");
            if (name == "zsh")
                launch.Environment["ZDOTDIR"] = Path.Combine(home, "rc");
            var screen = new VtScreen(120, 24);
            var directories = new List<string>();
            screen.DirectoryChanged += d => { lock (directories) directories.Add(d); };
            using var pty = Pty.Start(shell, launch.Arguments, "/", launch.Environment, 120, 24);
            screen.Reply += r => pty.Write(r); // fish waits for the answer to its device attribute query
            pty.Output += data => screen.Feed(data.Span);
            var target = Directory.CreateDirectory(Path.Combine(home, "a b%c")).FullName;
            await WaitFor(() => { lock (directories) return directories.Contains("/"); });
            pty.Write("cd " + ShellIntegration.Quote(target) + "\n");
            await WaitFor(() => { lock (directories) return directories.Contains(target); });
            if (name == "zsh")
            {
                // ~/.zshrc ran (ZDOTDIR was handed back to the user's), so the variable it sets is there
                var flag = Directory.CreateDirectory(Path.Combine(home, "flag1")).FullName;
                pty.Write("cd \"$HOME/flag$RC_USER_RC\"\n");
                await WaitFor(() => { lock (directories) return directories.Contains(flag); });
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
