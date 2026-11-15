using RavenCommander.Core;

namespace RavenCommander.Linux.Terminal;

/// <summary>
/// U03: prompt hooks that make the shell report its directory with OSC 7 after every command, so the panels
/// can follow it (the MC subshell behaviour).
/// </summary>
[Requirement("U03")]
public static class ShellIntegration
{
    /// <summary>For bash's PROMPT_COMMAND (keeps an existing one running after it).</summary>
    public const string BashPromptCommand =
        "printf '\\033]7;file://%s%s\\033\\\\' \"${HOSTNAME:-localhost}\" \"$(printf %s \"$PWD\" | sed 's/%/%25/g;s/ /%20/g')\"";

    /// <summary>zsh: a precmd hook (percent signs and spaces encoded, as in a file URI).</summary>
    public const string ZshHook =
        "__rc_osc7() { local p=${PWD//\\%/%25}; printf '\\033]7;file://%s%s\\a' \"${HOST:-localhost}\" \"${p// /%20}\"; }\n" +
        "autoload -Uz add-zsh-hook && add-zsh-hook precmd __rc_osc7\n";

    /// <summary>fish: runs on every prompt (passed with --init-command, after the user's config).</summary>
    public const string FishHook =
        "function __rc_osc7 --on-event fish_prompt; printf '\\e]7;file://%s%s\\a' $hostname (string replace -a ' ' '%20' -- (string replace -a '%' '%25' -- $PWD)); end";

    /// <summary>How a shell is started in the terminal: arguments and environment carrying the directory hook.</summary>
    public sealed record Launch(string Shell, IReadOnlyList<string> Arguments, Dictionary<string, string> Environment);

    /// <summary>
    /// The hooks per shell: bash through PROMPT_COMMAND, fish through --init-command, zsh through a ZDOTDIR
    /// whose .zshenv restores the user's ZDOTDIR, reads the user's .zshenv and adds the hook. Other shells
    /// start without one (the panel then does not follow).
    /// </summary>
    public static Launch Prepare(string shell, string? configDirectory = null)
    {
        var env = Pty.ShellEnvironment();
        switch (Path.GetFileName(shell))
        {
            case "bash":
                var existing = env.GetValueOrDefault("PROMPT_COMMAND");
                env["PROMPT_COMMAND"] = string.IsNullOrEmpty(existing) ? BashPromptCommand : BashPromptCommand + ";" + existing;
                return new Launch(shell, ["-i"], env);
            case "fish":
                return new Launch(shell, ["--init-command", FishHook], env);
            case "zsh":
                var dir = configDirectory ?? DefaultConfigDirectory();
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ".zshenv"), ZshEnv);
                if (env.TryGetValue("ZDOTDIR", out var user))
                    env["RC_USER_ZDOTDIR"] = user;
                env["ZDOTDIR"] = dir;
                return new Launch(shell, ["-i"], env);
            default:
                return new Launch(shell, [], env);
        }
    }

    /// <summary>Compatibility: the environment of <see cref="Prepare"/>.</summary>
    public static Dictionary<string, string> Environment(string shell) => Prepare(shell).Environment;

    private const string ZshEnv =
        "# RavenCommander: reports the directory to the file manager (OSC 7), then behaves like a normal zsh\n" +
        "if [[ -n \"${RC_USER_ZDOTDIR+x}\" ]]; then ZDOTDIR=\"$RC_USER_ZDOTDIR\"; unset RC_USER_ZDOTDIR; else unset ZDOTDIR; fi\n" +
        "[[ -f \"${ZDOTDIR:-$HOME}/.zshenv\" ]] && source \"${ZDOTDIR:-$HOME}/.zshenv\"\n" +
        "if [[ -o interactive ]]; then\n" + ZshHook + "fi\n";

    private static string DefaultConfigDirectory()
    {
        var runtime = System.Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var baseDir = !string.IsNullOrEmpty(runtime) && Directory.Exists(runtime)
            ? runtime
            : Path.Combine(Path.GetTempPath(), "ravencommander-" + System.Environment.UserName);
        return Path.Combine(baseDir, "ravencommander", "zsh");
    }

    /// <summary>The user's shell ($SHELL, else /bin/bash, else /bin/sh).</summary>
    public static string DefaultShell() =>
        System.Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s && File.Exists(s) ? s
        : File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";

    /// <summary>A shell-quoted argument ('…' with embedded quotes escaped).</summary>
    public static string Quote(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
