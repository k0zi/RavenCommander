using Avalonia.Input;

namespace RavenCommander.Desktop.Input;

/// <summary>Converts Avalonia key events to the normalized gesture strings of <see cref="Core.Commands.KeyMap"/>.</summary>
public static class GestureText
{
    public static string? From(Key key, KeyModifiers modifiers)
    {
        var name = KeyName(key);
        if (name is null)
            return null;
        var parts = new List<string>(4);
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");
        parts.Add(name);
        return string.Join('+', parts);
    }

    private static string? KeyName(Key key) => key switch
    {
        Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin => null,
        Key.Enter => "Enter",
        Key.Back => "Backspace",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Escape => "Escape",
        Key.Space => "Space",
        Key.Insert => "Insert",
        Key.Delete => "Delete",
        Key.Home => "Home",
        Key.End => "End",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        Key.Tab => "Tab",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.F1 and <= Key.F24 => "F" + (1 + (key - Key.F1)),
        _ => key.ToString(),
    };
}
