using RavenCommander.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Terminal;
using RavenCommander.Linux.Terminal;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>
/// U02/U03: the persistent shell of the window (MC subshell). Commands from the command line run in it;
/// the shell reports its directory after every command (OSC 7) and the active panel follows; when the panel
/// moves while the shell waits at its prompt, a "cd" brings the shell along.
/// </summary>
[Requirement("U02"), Requirement("U03")]
public sealed partial class TerminalViewModel(Action<Action> post) : ObservableObject, IDisposable
{
    private Pty? _pty;

    public readonly Lock Gate = new();
    public VtScreen Screen { get; } = new(80, 24);

    [ObservableProperty] public partial bool IsRunning { get; private set; }
    /// <summary>The shell printed its prompt (and its directory) after the last command.</summary>
    [ObservableProperty] public partial bool IsAtPrompt { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; } = Loc.T("Terminal");

    public string? Directory => Screen.WorkingDirectory;

    /// <summary>Raised (on the UI thread) when the shell changed directory.</summary>
    public event Action<string>? DirectoryChanged;
    /// <summary>Raised on the pty thread after the screen changed.</summary>
    public event Action? ScreenChanged;

    public string ScreenText
    {
        get
        {
            lock (Gate)
                return Screen.Text;
        }
    }

    /// <summary>Starts the user's shell in <paramref name="directory"/> (once).</summary>
    public void Start(string directory, string? shell = null)
    {
        if (_pty is { HasExited: false })
            return;
        shell ??= ShellIntegration.DefaultShell();
        Screen.DirectoryChanged += d => post(() =>
        {
            IsAtPrompt = true;
            DirectoryChanged?.Invoke(d);
        });
        Screen.TitleChanged += t => post(() => Title = t.Length > 0 ? t : Loc.T("Terminal"));
        Screen.Reply += r => _pty?.Write(r);
        var launch = ShellIntegration.Prepare(shell);
        _pty = Pty.Start(shell, launch.Arguments, directory, launch.Environment, Screen.Columns, Screen.Rows);
        _pty.Output += data =>
        {
            lock (Gate)
                Screen.Feed(data.Span);
            ScreenChanged?.Invoke();
        };
        _pty.Exited += _ => post(() =>
        {
            IsRunning = false;
            IsAtPrompt = false;
        });
        IsRunning = true;
    }

    public void Send(string text)
    {
        if (text.Contains('\r', StringComparison.Ordinal))
            IsAtPrompt = false;
        _pty?.Write(text);
    }

    /// <summary>Pastes text (bracketed when the program asked for it, so a pasted newline does not run anything by itself).</summary>
    public void Paste(string text) => Send(Screen.BracketedPaste ? "\x1b[200~" + text + "\x1b[201~" : text);

    /// <summary>Runs a command line in the shell.</summary>
    public void Run(string command) => Send(command + "\r");

    /// <summary>Brings the shell to <paramref name="directory"/> when it waits at its prompt somewhere else.</summary>
    public void FollowPanel(string directory)
    {
        if (!IsRunning || !IsAtPrompt || Directory == directory)
            return;
        // a leading space keeps it out of the shell history (HISTCONTROL=ignorespace)
        Run(" cd -- " + ShellIntegration.Quote(directory));
    }

    public void Resize(int columns, int rows)
    {
        lock (Gate)
            Screen.Resize(columns, rows);
        _pty?.Resize(Screen.Columns, Screen.Rows);
        ScreenChanged?.Invoke();
    }

    public void Dispose()
    {
        _pty?.Dispose();
        _pty = null;
    }
}
