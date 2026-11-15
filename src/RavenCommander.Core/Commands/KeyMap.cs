namespace RavenCommander.Core.Commands;

/// <summary>
/// A key binding: a normalized gesture string (e.g. "Ctrl+R", "Tab", "F5"), the command it runs
/// and the context where it applies ("panel", "commandline", "*" for everywhere).
/// </summary>
public sealed record KeyBinding(string Gesture, string CommandId, string Context = KeyMap.AnyContext);

public sealed record KeyBindingConflict(string Gesture, string Context, IReadOnlyList<string> CommandIds);

/// <summary>A key profile: an ordered set of bindings resolved by gesture and context.</summary>
public sealed class KeyMap
{
    public const string AnyContext = "*";

    private readonly List<KeyBinding> _bindings = [];

    public KeyMap(string name, IEnumerable<KeyBinding>? bindings = null)
    {
        Name = name;
        if (bindings != null)
            foreach (var b in bindings)
                Add(b);
    }

    public string Name { get; }
    public IReadOnlyList<KeyBinding> Bindings => _bindings;

    public void Add(KeyBinding binding) =>
        _bindings.Add(binding with { Gesture = NormalizeSequence(binding.Gesture) });

    /// <summary>Removes the bindings of a gesture in a context (user overrides, U01).</summary>
    public int Remove(string gesture, string context)
    {
        var g = NormalizeSequence(gesture);
        return _bindings.RemoveAll(b => b.Gesture == g && b.Context == context);
    }

    /// <summary>The gestures bound to a command (for menus, the palette and help).</summary>
    public IReadOnlyList<string> GesturesOf(string commandId) =>
        [.. _bindings.Where(b => b.CommandId == commandId).Select(b => b.Gesture).Distinct()];

    /// <summary>True when <paramref name="sequence"/> starts a longer binding (an MC "Ctrl+X …" prefix).</summary>
    public bool IsPrefix(string sequence, string context)
    {
        var prefix = NormalizeSequence(sequence) + " ";
        return _bindings.Any(b => b.Gesture.StartsWith(prefix, StringComparison.Ordinal) && (b.Context == context || b.Context == AnyContext));
    }

    /// <summary>Normalizes each gesture of a space separated chord: "ctrl+x c" → "Ctrl+X C".</summary>
    public static string NormalizeSequence(string sequence) =>
        string.Join(' ', sequence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NormalizeGesture));

    public KeyMap Clone(string? name = null) => new(name ?? Name, _bindings);

    /// <summary>A binding in the specific context wins over a global one.</summary>
    public string? Resolve(string gesture, string context)
    {
        var g = NormalizeSequence(gesture);
        string? fallback = null;
        foreach (var b in _bindings)
        {
            if (!string.Equals(b.Gesture, g, StringComparison.Ordinal))
                continue;
            if (string.Equals(b.Context, context, StringComparison.Ordinal))
                return b.CommandId;
            if (b.Context == AnyContext)
                fallback ??= b.CommandId;
        }
        return fallback;
    }

    public IReadOnlyList<KeyBindingConflict> FindConflicts() =>
        _bindings
            .GroupBy(b => (b.Gesture, b.Context))
            .Where(g => g.Select(b => b.CommandId).Distinct().Count() > 1)
            .Select(g => new KeyBindingConflict(g.Key.Gesture, g.Key.Context, g.Select(b => b.CommandId).Distinct().ToList()))
            .ToList();

    private static readonly string[] ModifierOrder = ["Ctrl", "Alt", "Shift", "Meta"];

    /// <summary>Puts modifiers in a fixed order and normalizes their spelling: "shift+ctrl+a" → "Ctrl+Shift+A".</summary>
    public static string NormalizeGesture(string gesture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gesture);
        var parts = gesture.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (gesture.EndsWith("++", StringComparison.Ordinal))
            parts = [.. parts, "+"];
        var mods = new HashSet<string>(StringComparer.Ordinal);
        string? key = null;
        foreach (var part in parts)
        {
            var m = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => "Ctrl",
                "alt" => "Alt",
                "shift" => "Shift",
                "meta" or "win" or "super" or "cmd" => "Meta",
                _ => null,
            };
            if (m != null)
                mods.Add(m);
            else
                key = part.Length == 1 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..];
        }
        if (key is null)
            throw new ArgumentException($"Gesture '{gesture}' has no key.", nameof(gesture));
        var ordered = ModifierOrder.Where(mods.Contains).Append(key);
        return string.Join('+', ordered);
    }
}

/// <summary>The outcome of one key press for <see cref="KeySequenceTracker"/>.</summary>
public enum KeyResolution
{
    /// <summary>Nothing is bound (the key goes to the control).</summary>
    None,
    /// <summary>The first part of a chord: wait for the next key.</summary>
    Pending,
    Command,
}

/// <summary>
/// U01: follows multi-key bindings ("Ctrl+X C" in the MC profile). A prefix waits for the next key; a key
/// that completes nothing drops the prefix (and is not handed on, as in MC).
/// </summary>
[Requirement("U01")]
public sealed class KeySequenceTracker(KeyMap map)
{
    public KeyMap Map { get; set; } = map;
    public string? Pending { get; private set; }

    public (KeyResolution Result, string? CommandId) Feed(string gesture, string context)
    {
        var sequence = Pending is null ? KeyMap.NormalizeGesture(gesture) : Pending + " " + KeyMap.NormalizeGesture(gesture);
        var wasPending = Pending != null;
        Pending = null;
        if (Map.Resolve(sequence, context) is { } command)
            return (KeyResolution.Command, command);
        if (Map.IsPrefix(sequence, context))
        {
            Pending = sequence;
            return (KeyResolution.Pending, null);
        }
        // an unknown second key ends the chord and is swallowed
        return wasPending ? (KeyResolution.Pending, null) : (KeyResolution.None, null);
    }

    public void Reset() => Pending = null;
}
