namespace RavenCommander.Core.Commands;

/// <summary>Context a command runs in; the host (Desktop, CLI, tests) supplies the concrete type.</summary>
public interface ICommandContext;

public sealed record CommandParameter(string Name, Type Type, bool IsRequired = false, string? Description = null);

/// <summary>Arguments passed to a command (empty for a plain key press).</summary>
public sealed class CommandArgs
{
    public static readonly CommandArgs Empty = new(new Dictionary<string, object?>());

    private readonly IReadOnlyDictionary<string, object?> _values;

    public CommandArgs(IReadOnlyDictionary<string, object?> values) => _values = values;

    public T? Get<T>(string name) => _values.TryGetValue(name, out var v) && v is T t ? t : default;
    public bool Contains(string name) => _values.ContainsKey(name);
}

/// <summary>
/// One user-facing action with a stable id. Menus, the function key bar, the CLI and key
/// bindings all invoke commands by this id, so they always run the same behavior.
/// </summary>
public sealed class CommandDefinition
{
    public CommandDefinition(
        string id,
        string title,
        Func<ICommandContext, CommandArgs, CancellationToken, Task> execute,
        Func<ICommandContext, bool>? canExecute = null,
        IReadOnlyList<CommandParameter>? parameters = null,
        IReadOnlyList<string>? requirements = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Title = title;
        _execute = execute;
        _canExecute = canExecute;
        Parameters = parameters ?? [];
        Requirements = requirements ?? [];
    }

    private readonly Func<ICommandContext, CommandArgs, CancellationToken, Task> _execute;
    private readonly Func<ICommandContext, bool>? _canExecute;

    public string Id { get; }
    public string Title { get; }
    public IReadOnlyList<CommandParameter> Parameters { get; }
    /// <summary>Plan requirement ids this command implements (e.g. "P01").</summary>
    public IReadOnlyList<string> Requirements { get; }

    public bool CanExecute(ICommandContext context) => _canExecute?.Invoke(context) ?? true;

    public Task ExecuteAsync(ICommandContext context, CommandArgs args, CancellationToken cancellationToken)
    {
        foreach (var p in Parameters)
            if (p.IsRequired && !args.Contains(p.Name))
                throw new ArgumentException($"Command '{Id}' requires parameter '{p.Name}'.");
        return _execute(context, args, cancellationToken);
    }
}
