using RavenCommander.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Tools;

namespace RavenCommander.Desktop.ViewModels;

public sealed record RenameRow(string OldName, string NewName, string? Error)
{
    public bool HasError => Error != null;
    public string Status => Error ?? (OldName == NewName ? Loc.T("unchanged") : string.Empty);
}

/// <summary>F07: the batch rename window; the preview follows every change of the rule.</summary>
[Requirement("F07")]
public sealed partial class MultiRenameViewModel : ObservableObject
{
    private readonly ProviderRegistry _providers;
    private readonly IReadOnlyList<(FileRef Ref, FileEntry Entry)> _items;
    private readonly Func<Location, IReadOnlySet<FileName>> _existing;
    private IReadOnlyList<RenameItem> _preview = [];

    public MultiRenameViewModel(ProviderRegistry providers, IReadOnlyList<(FileRef Ref, FileEntry Entry)> items,
        Func<Location, IReadOnlySet<FileName>> existing)
    {
        _providers = providers;
        _items = items;
        _existing = existing;
        UpdatePreview();
    }

    [ObservableProperty] public partial string NameMask { get; set; } = "[N]";
    [ObservableProperty] public partial string ExtensionMask { get; set; } = "[E]";
    [ObservableProperty] public partial string Search { get; set; } = string.Empty;
    [ObservableProperty] public partial string Replace { get; set; } = string.Empty;
    [ObservableProperty] public partial bool SearchIsRegex { get; set; }
    [ObservableProperty] public partial bool SearchCaseSensitive { get; set; }
    [ObservableProperty] public partial int CaseIndex { get; set; }
    [ObservableProperty] public partial string CounterStart { get; set; } = "1";
    [ObservableProperty] public partial string CounterStep { get; set; } = "1";
    [ObservableProperty] public partial string CounterWidth { get; set; } = "1";
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool CanUndo { get; private set; }

    public ObservableCollection<RenameRow> Rows { get; } = [];

    /// <summary>The new names typed one by one (from the editor list); <c>null</c>: the rule builds them.</summary>
    [ObservableProperty] public partial IReadOnlyList<string>? ExplicitNames { get; set; }

    /// <summary>Saved templates (F07): read and written by the host (settings.json).</summary>
    public Func<IReadOnlyDictionary<string, RenameRule>>? LoadTemplates { get; init; }
    public Action<IReadOnlyDictionary<string, RenameRule>>? SaveTemplates { get; init; }

    /// <summary>Opens a text file in an editor and completes when the editor is closed; false: no editor.</summary>
    public Func<string, Task<bool>>? EditFile { get; init; }

    public IReadOnlyList<string> TemplateNames => LoadTemplates?.Invoke().Keys.Order(StringComparer.CurrentCulture).ToList() ?? [];

    /// <summary>Saves the current rule (without an edited name list) under <paramref name="name"/>.</summary>
    public bool SaveTemplate(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || LoadTemplates is null || SaveTemplates is null || Rule(out _) is not { } rule)
            return false;
        var all = new Dictionary<string, RenameRule>(LoadTemplates()) { [name] = rule with { ExplicitNames = null } };
        SaveTemplates(all);
        OnPropertyChanged(nameof(TemplateNames));
        return true;
    }

    public bool LoadTemplate(string name)
    {
        if (LoadTemplates?.Invoke().GetValueOrDefault(name) is not { } r)
            return false;
        ExplicitNames = null;
        NameMask = r.NameMask;
        ExtensionMask = r.ExtensionMask;
        Search = r.Search;
        Replace = r.Replace;
        SearchIsRegex = r.SearchIsRegex;
        SearchCaseSensitive = r.SearchCaseSensitive;
        CaseIndex = (int)r.Case;
        CounterStart = r.CounterStart.ToString(CultureInfo.InvariantCulture);
        CounterStep = r.CounterStep.ToString(CultureInfo.InvariantCulture);
        CounterWidth = r.CounterWidth.ToString(CultureInfo.InvariantCulture);
        StatusText = Loc.F("Template “{0}” loaded. ", name) + StatusText;
        return true;
    }

    public bool DeleteTemplate(string name)
    {
        if (LoadTemplates is null || SaveTemplates is null)
            return false;
        var all = new Dictionary<string, RenameRule>(LoadTemplates());
        if (!all.Remove(name))
            return false;
        SaveTemplates(all);
        OnPropertyChanged(nameof(TemplateNames));
        return true;
    }

    /// <summary>
    /// F07 (TC "edit names"): the new names go to a text file, one per line, for an editor; after it is
    /// closed the lines become the new names (the same number of lines is required).
    /// </summary>
    public async Task<bool> EditNamesAsync()
    {
        if (EditFile is null)
            return false;
        if (_preview.Any(p => p.NewName is not null && p.NewName.Value.Display.Contains('\n', StringComparison.Ordinal)))
        {
            StatusText = Loc.T("A name containing a newline cannot be edited in the list.");
            return false;
        }
        var path = Path.Combine(Path.GetTempPath(), $"ravencommander-names-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
        try
        {
            var current = _preview.Select(p => p.NewName?.Display ?? p.Source.Name.Display);
            await File.WriteAllTextAsync(path, string.Join('\n', current) + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            if (!await EditFile(path))
            {
                StatusText = Loc.T("No external editor set (Settings → External editor).");
                return false;
            }
            var lines = (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
            if (lines.Count > 0 && lines[^1].Length == 0)
                lines.RemoveAt(lines.Count - 1); // the final line break
            ExplicitNames = lines;
            return true;
        }
        finally
        {
            File.Delete(path);
        }
    }
    public IReadOnlyList<RenameStep> LastSteps { get; private set; } = [];
    public IReadOnlyList<string> Cases { get; } = [Loc.T("Unchanged"), Loc.T("lowercase"), Loc.T("UPPERCASE"), Loc.T("Title Case")];

    /// <summary>Raised after a rename or undo (the panels reload).</summary>
    public event Action? Renamed;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(StatusText) or nameof(CanUndo)))
            UpdatePreview();
    }

    private RenameRule? Rule(out string? error)
    {
        error = null;
        static int? Number(string text) => int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;
        if (Number(CounterStart) is not { } start || Number(CounterStep) is not { } step || Number(CounterWidth) is not { } width || width is < 1 or > 12)
        {
            error = Loc.T("Counter start, step and width must be integers (width 1–12).");
            return null;
        }
        return new RenameRule
        {
            NameMask = NameMask,
            ExtensionMask = ExtensionMask,
            Search = Search,
            Replace = Replace,
            SearchIsRegex = SearchIsRegex,
            SearchCaseSensitive = SearchCaseSensitive,
            Case = (NameCase)CaseIndex,
            CounterStart = start,
            CounterStep = step,
            CounterWidth = width,
            ExplicitNames = ExplicitNames,
        };
    }

    private void UpdatePreview()
    {
        if (_items is null)
            return; // during construction
        var rule = Rule(out var error);
        Rows.Clear();
        if (rule is null)
        {
            _preview = [];
            StatusText = error!;
            return;
        }
        _preview = MultiRename.Preview(_items, rule, _existing);
        foreach (var p in _preview)
            Rows.Add(new RenameRow(p.Source.Name.Display, p.NewName?.Display ?? string.Empty, p.Error));
        var errors = _preview.Count(p => p.Error != null);
        var changes = _preview.Count(p => p.Changes);
        StatusText = errors > 0
            ? string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} errors – fix the rule"), errors)
            : string.Format(CultureInfo.CurrentCulture, Loc.T("Renaming {0:N0} of {1:N0} items"), changes, _preview.Count);
    }

    private bool _executed;

    /// <summary>A rule without errors that changes something, not yet carried out (after undo it can run again).</summary>
    public bool CanExecute => !_executed && _preview.Count > 0 && _preview.All(p => p.Error is null) && _preview.Any(p => p.Changes);

    public async Task<bool> ExecuteAsync()
    {
        if (!CanExecute)
            return false;
        try
        {
            LastSteps = await new MultiRename(_providers).ExecuteAsync(_preview, CancellationToken.None);
        }
        catch (FileSystemException ex)
        {
            StatusText = Loc.T("Error, nothing was changed: ") + ex.Message;
            return false;
        }
        _executed = true;
        CanUndo = LastSteps.Count > 0;
        StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} items renamed."), LastSteps.Count);
        Renamed?.Invoke();
        return true;
    }

    public async Task<bool> UndoAsync()
    {
        if (LastSteps.Count == 0)
            return false;
        try
        {
            await new MultiRename(_providers).UndoAsync(LastSteps, CancellationToken.None);
        }
        catch (FileSystemException ex)
        {
            StatusText = Loc.T("Undo failed: ") + ex.Message;
            return false;
        }
        LastSteps = [];
        _executed = false;
        CanUndo = false;
        StatusText = Loc.T("Undone.");
        Renamed?.Invoke();
        return true;
    }
}
