using RavenCommander.Core;
using RavenCommander.Core.Commands;

namespace RavenCommander.Core.Tests;

public class CommandTests
{
    private sealed class Ctx : ICommandContext
    {
        public int Runs;
        public bool Enabled = true;
    }

    [Theory]
    [InlineData("shift+ctrl+a", "Ctrl+Shift+A")]
    [InlineData("Control+R", "Ctrl+R")]
    [InlineData("tab", "Tab")]
    [InlineData("alt+f4", "Alt+F4")]
    [InlineData("Ctrl++", "Ctrl++")]
    public void Gestures_are_normalized(string input, string expected) =>
        Assert.Equal(expected, KeyMap.NormalizeGesture(input));

    [Fact, Requirement("U01")]
    public void Context_binding_wins_over_global()
    {
        var map = new KeyMap("t", [new("F2", "global.cmd"), new("F2", "panel.cmd", "panel")]);
        Assert.Equal("panel.cmd", map.Resolve("f2", "panel"));
        Assert.Equal("global.cmd", map.Resolve("F2", "editor"));
        Assert.Null(map.Resolve("F3", "panel"));
    }

    [Fact, Requirement("U01")]
    public void Conflicts_are_reported()
    {
        var map = new KeyMap("t", [new("Ctrl+R", "a", "panel"), new("ctrl+r", "b", "panel"), new("Ctrl+R", "c", "editor")]);
        var conflict = Assert.Single(map.FindConflicts());
        Assert.Equal("Ctrl+R", conflict.Gesture);
        Assert.Equal(["a", "b"], conflict.CommandIds);
    }

    [Fact]
    public async Task Registry_runs_available_commands_only()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDefinition("x", "X", (c, _, _) =>
        {
            ((Ctx)c).Runs++;
            return Task.CompletedTask;
        }, c => ((Ctx)c).Enabled));
        var ctx = new Ctx();
        Assert.True(await registry.TryExecuteAsync("x", ctx, cancellationToken: TestContext.Current.CancellationToken));
        ctx.Enabled = false;
        Assert.False(await registry.TryExecuteAsync("x", ctx, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(await registry.TryExecuteAsync("missing", ctx, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, ctx.Runs);
        Assert.Throws<InvalidOperationException>(() => registry.Register(new CommandDefinition("x", "dup", (_, _, _) => Task.CompletedTask)));
    }

    [Fact]
    public async Task Required_parameter_is_enforced()
    {
        var cmd = new CommandDefinition("p", "P", (_, _, _) => Task.CompletedTask,
            parameters: [new CommandParameter("path", typeof(string), IsRequired: true)]);
        await Assert.ThrowsAsync<ArgumentException>(() => cmd.ExecuteAsync(new Ctx(), CommandArgs.Empty, TestContext.Current.CancellationToken));
        await cmd.ExecuteAsync(new Ctx(), new CommandArgs(new Dictionary<string, object?> { ["path"] = "/" }), TestContext.Current.CancellationToken);
    }
}
