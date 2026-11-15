namespace RavenCommander.Core.Commands;

public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandDefinition> _commands = new(StringComparer.Ordinal);

    public IEnumerable<CommandDefinition> All => _commands.Values;

    public void Register(CommandDefinition command)
    {
        if (!_commands.TryAdd(command.Id, command))
            throw new InvalidOperationException($"Command '{command.Id}' is already registered.");
    }

    public bool TryGet(string id, out CommandDefinition command) => _commands.TryGetValue(id, out command!);

    public CommandDefinition Get(string id) =>
        TryGet(id, out var c) ? c : throw new KeyNotFoundException($"Unknown command '{id}'.");

    /// <summary>Runs a command if it exists and is available; returns false otherwise.</summary>
    public async Task<bool> TryExecuteAsync(string id, ICommandContext context, CommandArgs? args = null, CancellationToken cancellationToken = default)
    {
        if (!TryGet(id, out var command) || !command.CanExecute(context))
            return false;
        await command.ExecuteAsync(context, args ?? CommandArgs.Empty, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
