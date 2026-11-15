using RavenCommander.Core;
using RavenCommander.Core.Commands;

namespace RavenCommander.Desktop.Input;

/// <summary>User changes to a key profile (keys.json): bindings added and gestures removed.</summary>
public sealed record KeyOverrides
{
    public string Profile { get; init; } = KeyProfiles.TotalCommander;
    public List<KeyBinding> Add { get; init; } = [];
    public List<KeyBinding> Remove { get; init; } = [];
}

/// <summary>
/// U01: the Total Commander and Midnight Commander key profiles. Both share the commands; the MC profile
/// adds the Ctrl+X chords, F2 user menu, F9 command menu, Ctrl+\ hotlist and the other MC keys.
/// </summary>
[Requirement("U01")]
public static class KeyProfiles
{
    public const string TotalCommander = "tc";
    public const string MidnightCommander = "mc";
    public static IReadOnlyList<string> Names { get; } = [TotalCommander, MidnightCommander];

    public static KeyMap Create(string profile, KeyOverrides? overrides = null)
    {
        var map = DefaultKeyMap.Create().Clone(profile);
        if (profile == MidnightCommander)
            ApplyMidnightCommander(map);
        foreach (var b in DefaultKeyMap.Extras(profile))
            map.Add(b);
        if (overrides != null && overrides.Profile == profile)
        {
            foreach (var r in overrides.Remove)
                map.Remove(r.Gesture, r.Context);
            foreach (var a in overrides.Add)
            {
                map.Remove(a.Gesture, a.Context);
                map.Add(a);
            }
        }
        return map;
    }

    private static void ApplyMidnightCommander(KeyMap map)
    {
        const string P = DefaultKeyMap.PanelContext;
        void Set(string gesture, string command, string context = P)
        {
            map.Remove(gesture, context);
            map.Add(new KeyBinding(gesture, command, context));
        }
        map.Remove("Ctrl+X", P); // the MC chord prefix (cutting files: Shift+Delete-like keys are not used in MC)
        Set("F2", CommandIds.UserMenu);
        Set("F9", CommandIds.Palette, KeyMap.AnyContext);
        Set("Ctrl+Backslash", CommandIds.Hotlist);
        Set("Ctrl+T", CommandIds.ToggleMark);                // MC marks with Ctrl+T (tabs: Ctrl+Shift+N below)
        Set("Ctrl+Shift+N", CommandIds.TabNew, KeyMap.AnyContext);
        Set("Ctrl+S", CommandIds.QuickFilterMode, KeyMap.AnyContext);
        Set("Alt+C", CommandIds.EditPath, KeyMap.AnyContext);
        Set("Alt+Y", CommandIds.HistoryBack);
        Set("Alt+U", CommandIds.HistoryForward);
        Set("Alt+Shift+H", CommandIds.HistoryList);
        Set("Alt+OemPeriod", CommandIds.ToggleHidden, KeyMap.AnyContext);
        Set("Alt+OemComma", CommandIds.LayoutStacked, KeyMap.AnyContext);
        Set("Ctrl+X C", CommandIds.Properties);
        Set("Ctrl+X O", CommandIds.Properties);
        Set("Ctrl+X S", CommandIds.SymbolicLink);
        Set("Ctrl+X L", CommandIds.HardLink);
        Set("Ctrl+X Ctrl+S", CommandIds.EditLink);
        Set("Ctrl+X D", CommandIds.CompareDirectories, KeyMap.AnyContext);
        Set("Ctrl+X I", CommandIds.InfoPanel, KeyMap.AnyContext);
        Set("Ctrl+X Q", CommandIds.QuickView, KeyMap.AnyContext);
        Set("Ctrl+X T", CommandIds.TreePanel, KeyMap.AnyContext);
        Set("Ctrl+X Shift+1", CommandIds.Tools);           // MC: Ctrl+X ! external panelize (among the tools)
        Set("Ctrl+X A", CommandIds.Connections, KeyMap.AnyContext);
        Set("Subtract", CommandIds.UnselectMask);
        Set("Oem5", CommandIds.UnselectMask);               // MC "\": unselect group
        Set("Alt+Shift+Oem2", CommandIds.Search, KeyMap.AnyContext); // MC Alt+? find file
    }

    /// <summary>Gestures bound twice in the same context.</summary>
    public static IReadOnlyList<KeyBindingConflict> Conflicts(KeyMap map) => map.FindConflicts();
}
