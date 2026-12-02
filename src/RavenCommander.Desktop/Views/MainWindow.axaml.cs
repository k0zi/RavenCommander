using Avalonia.Media;
using Avalonia.Automation;
using RavenCommander.Core.Localization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Notifications;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

public partial class MainWindow : RiceWindow
{
    private MainViewModel? _vm;

    static MainWindow()
    {
        // before any key reaches the ribbon (its own handlers come later): once its key tips are gone it must not
        // take Alt / F10 (Quit) again; F9 turns them on for one round
        KeyDownEvent.AddClassHandler<MainWindow>((w, _) =>
        {
            if (!w.Ribbon.AreKeyTipsShown)
                w.Ribbon.IsKeyTipsEnabled = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public MainWindow()
    {
        InitializeComponent();
        // Tunnel: the panel key map sees keys before the list or other controls handle them.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
        // Shift released: the next Shift + cursor key decides again whether it marks or unmarks (TC)
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift && _vm is { } vm)
            {
                vm.Left.Model.EndMarkPaint();
                vm.Right.Model.EndMarkPaint();
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Opened += async (_, _) =>
        {
            FocusActivePanel();
            if (_vm != null)
                await _vm.ResumeInterruptedJobsAsync();
        };
        Closing += (_, _) => _vm?.SaveSession();
        // U02: the command line keeps its own keys (Tab completes instead of moving the focus)
        CommandBox.AddHandler(KeyDownEvent, OnCommandBoxKey, RoutingStrategies.Tunnel);
        TerminalSplitter.DragDelta += (_, e) => TerminalHost.Height = Math.Clamp(TerminalHost.Height - e.Vector.Y, 80, Math.Max(120, Bounds.Height - 200));
        // U06: right-to-left languages mirror the layout
        if (System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft)
            FlowDirection = Avalonia.Media.FlowDirection.RightToLeft;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null)
        {
            _vm.FocusActiveRequested -= FocusActivePanel;
            _vm.EditPathRequested -= FocusPathEditor;
            _vm.CloseRequested -= Close;
            _vm.Notice -= ShowNotice;
            _vm.Info -= ShowInfo;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.EqualizeRequested -= ApplyLayout;
            _vm.FocusTreeRequested -= FocusTree;
            _vm.FocusCommandLineRequested -= FocusCommandBox;
            _vm.FocusTerminalRequested -= FocusTerminal;
            _vm.PaletteRequested -= ShowPalette;
        }
        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.Dialogs ??= new RiceDialogService(this);
            _vm.Windows ??= new WindowService(this);
            _vm.Clipboard ??= new AvaloniaClipboardService(() => TopLevel.GetTopLevel(this)?.Clipboard);
            _vm.FocusActiveRequested += FocusActivePanel;
            _vm.EditPathRequested += FocusPathEditor;
            _vm.CloseRequested += Close;
            _vm.Notice += ShowNotice;
            _vm.Info += ShowInfo;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.EqualizeRequested += ApplyLayout;
            _vm.FocusTreeRequested += FocusTree;
            _vm.FocusCommandLineRequested += FocusCommandBox;
            _vm.FocusTerminalRequested += FocusTerminal;
            _vm.PaletteRequested += ShowPalette;
            _vm.RibbonChanged += BuildRibbon;
            _vm.CommandExecuted += RefreshRibbon;
            _vm.RibbonKeyTipsRequested += ShowRibbonKeyTips;
            BuildRibbon();
            Ribbon.PropertyChanged += (_, e) =>
            {
                if (e.Property.Name == nameof(RiceRibbon.IsMinimized) && _vm is { } v)
                    v.RibbonMinimized = Ribbon.IsMinimized;
            };
            BuildFunctionBar();
            ApplyZoom();
            ApplyFileIcons();
        }
        ApplyLayout();
    }

    private PanelView ActiveView => _vm?.ActiveSide == _vm?.RightSide ? RightSideView.PanelView : LeftSideView.PanelView;

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsStacked) or nameof(MainViewModel.IsSinglePanel)
            or nameof(MainViewModel.Active) or nameof(MainViewModel.ActiveSide))
            ApplyLayout();
        if (e.PropertyName is nameof(MainViewModel.PanelFontSize) or nameof(MainViewModel.Zoom))
            ApplyZoom();
        if (e.PropertyName == nameof(MainViewModel.ShowFileIcons))
            ApplyFileIcons();
        if (e.PropertyName == nameof(MainViewModel.IsTerminalVisible) && _vm is { IsTerminalVisible: true } vm)
            Terminal.DataContext = vm.Terminal;
        if (e.PropertyName == nameof(MainViewModel.KeyMap))
            BuildRibbon();
        if (e.PropertyName is nameof(MainViewModel.Active) or nameof(MainViewModel.ActiveSide) or nameof(MainViewModel.IsTerminalVisible)
            or nameof(MainViewModel.IsStacked) or nameof(MainViewModel.IsSinglePanel) or nameof(MainViewModel.LinkedNavigation))
            RefreshRibbon();
    }

    /// <summary>P01: side by side, above each other, or only the active side; also resets the sizes to equal.</summary>
    private void ApplyLayout()
    {
        if (_vm is null)
            return;
        var stacked = _vm.IsStacked;
        var single = _vm.IsSinglePanel;
        PanelsGrid.ColumnDefinitions.Clear();
        PanelsGrid.RowDefinitions.Clear();
        var defs = single ? "*" : "*,4,*";
        if (stacked)
            PanelsGrid.RowDefinitions = RowDefinitions.Parse(defs);
        else
            PanelsGrid.ColumnDefinitions = ColumnDefinitions.Parse(defs);
        var leftActive = _vm.ActiveSide == _vm.LeftSide;
        LeftSideView.IsVisible = !single || leftActive;
        RightSideView.IsVisible = !single || !leftActive;
        Splitter.IsVisible = !single;
        Splitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        void Place(Control c, int index)
        {
            Grid.SetRow(c, stacked ? index : 0);
            Grid.SetColumn(c, stacked ? 0 : index);
        }
        Place(LeftSideView, 0);
        Place(Splitter, single ? 0 : 1);
        Place(RightSideView, single ? 0 : 2);
    }

    private void FocusActivePanel() => ActiveView.FocusList();

    // ---- command line, terminal, palette, menu (U02–U04, U06) ----

    private void FocusCommandBox() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        CommandBox.Focus();
        CommandBox.CaretIndex = CommandBox.Text?.Length ?? 0;
    }, Avalonia.Threading.DispatcherPriority.Input);

    private void FocusTerminal() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_vm != null)
            Terminal.DataContext = _vm.Terminal;
        Terminal.Focus();
    }, Avalonia.Threading.DispatcherPriority.Input);

    private async void OnCommandBoxKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                await _vm.ExecuteCommandLineAsync();
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                if (_vm.CompleteCommandLine(_vm.CommandLine) is { } completed)
                {
                    _vm.CommandLine = completed;
                    CommandBox.CaretIndex = completed.Length;
                }
                break;
            case Key.Up:
                e.Handled = true;
                _vm.HistoryStep(1);
                CommandBox.CaretIndex = _vm.CommandLine.Length;
                break;
            case Key.Down:
                e.Handled = true;
                _vm.HistoryStep(-1);
                CommandBox.CaretIndex = _vm.CommandLine.Length;
                break;
            case Key.Escape:
                e.Handled = true;
                _vm.CommandLine = string.Empty;
                FocusActivePanel();
                break;
            case Key.O when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true;
                _vm.ToggleTerminal();
                break;
        }
    }

    private void ShowPalette()
    {
        if (_vm is null)
            return;
        var vm = _vm;
        var items = vm.PaletteEntries().Select(entry => new RiceCommandItem(entry.Title, () => _ = vm.ExecuteAsync(entry.Id))
        {
            Description = entry.Keys,
            Category = entry.Category,
            Keywords = entry.Id,
        }).ToList();
        RiceCommandPalette.Show(items, this, Loc.T("Search commands…"));
    }

    /// <summary>The ribbon buttons with the command they run (for the toggle and enabled states).</summary>
    private readonly List<(string Command, Button Button)> _ribbonButtons = [];

    /// <summary>U04: the ribbon, built from its layout (labels in the chosen language, keys of the profile in the tooltips).</summary>
    private void BuildRibbon()
    {
        if (_vm is null)
            return;
        var vm = _vm;
        _ribbonButtons.Clear();
        var selected = Ribbon.SelectedIndex;
        var tabs = new List<RiceRibbonTab>();
        foreach (var tabSpec in vm.RibbonLayout)
        {
            var tab = new RiceRibbonTab { Header = Loc.T(tabSpec.Title) };
            foreach (var groupSpec in tabSpec.Groups)
            {
                var group = new RiceRibbonGroup { Header = Loc.T(groupSpec.Title) };
                if (groupSpec.Items.Count > 0 && CommandIcons.Of(groupSpec.Items[0].Command) is { } groupIcon)
                    group.Icon = groupIcon;
                foreach (var item in groupSpec.Items)
                {
                    if (!vm.Commands.TryGet(item.Command, out _))
                        continue; // a command of an older version
                    var button = vm.IsChecked(item.Command) is null ? new RiceRibbonButton() : new RiceRibbonToggleButton();
                    var label = vm.RibbonLabel(item);
                    var keys = vm.KeyMap.GesturesOf(item.Command);
                    // a large button's label breaks between words only (long German or French words stay whole)
                    button.Content = item.Size == RibbonItemSize.Large
                        ? new TextBlock { Text = TwoLines(label), TextWrapping = TextWrapping.NoWrap, TextAlignment = TextAlignment.Center }
                        : label;

                    button.Size = item.Size switch
                    {
                        RibbonItemSize.Large => RiceRibbonItemSize.Large,
                        RibbonItemSize.Small => RiceRibbonItemSize.Small,
                        _ => RiceRibbonItemSize.Medium,
                    };
                    if (CommandIcons.Of(item.Command) is { } icon)
                        button.Icon = icon;
                    var title = vm.CommandTitle(item.Command);
                    ToolTip.SetTip(button, keys.Count > 0 ? $"{title} ({keys[0]})" : title);
                    AutomationProperties.SetName(button, label);
                    var id = item.Command;
                    button.Click += async (_, _) =>
                    {
                        await vm.ExecuteAsync(id);
                        FocusActivePanel();
                    };
                    group.Items.Add(button);
                    _ribbonButtons.Add((id, button));
                }
                tab.Groups.Add(group);
            }
            AssignKeyTips(tab);
            tabs.Add(tab);
        }
        Ribbon.ItemsSource = tabs;
        Ribbon.SelectedIndex = selected >= 0 && selected < tabs.Count ? selected : 0;
        Ribbon.ApplicationButtonContent = Loc.T("File");
        Ribbon.ApplicationMenu = BuildApplicationMenu(vm);
        Ribbon.IsMinimized = vm.RibbonMinimized;
        RefreshRibbon();
    }

    /// <summary>A long label of several words on two lines, broken at the space nearest the middle.</summary>
    internal static string TwoLines(string label)
    {
        if (label.Length <= 10)
            return label;
        var best = -1;
        for (var i = 0; i < label.Length; i++)
            if (label[i] == ' ' && (best < 0 || Math.Abs(i - label.Length / 2) < Math.Abs(best - label.Length / 2)))
                best = i;
        return best < 0 ? label : label[..best] + "\n" + label[(best + 1)..];
    }

    /// <summary>
    /// Key tips of a tab's buttons from their labels (a large button's label is a TextBlock the ribbon cannot read):
    /// a letter of the label (word initials first), else a digit, else Y1…Y9, so that no tip starts another one.
    /// </summary>
    internal static void AssignKeyTips(RiceRibbonTab tab)
    {
        var used = new HashSet<string>(StringComparer.Ordinal) { "Y" };
        var spare = new Queue<string>([.. Enumerable.Range(1, 9).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            .. Enumerable.Range(1, 9).Select(i => "Y" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        foreach (var button in tab.Groups.OfType<RiceRibbonGroup>().SelectMany(g => g.Items.OfType<Button>()))
        {
            var label = (button.Content as string ?? (button.Content as TextBlock)?.Text ?? string.Empty).Replace('\n', ' ');
            var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var candidates = words.Select(w => w[0]).Concat(label.Where(char.IsLetter))
                .Select(c => char.ToUpperInvariant(c).ToString())
                .Where(c => c[0] is >= 'A' and <= 'Z');
            var tip = candidates.FirstOrDefault(c => !used.Contains(c));
            while (tip is null && spare.TryDequeue(out var next))
                if (!used.Contains(next))
                    tip = next;
            if (tip is null)
                continue;
            used.Add(tip);
            RiceRibbon.SetKeyTip(button, tip);
        }
    }

    private MenuFlyout BuildApplicationMenu(MainViewModel vm)
    {
        var flyout = new MenuFlyout();
        foreach (var id in DefaultRibbon.ApplicationMenu)
        {
            if (id == MainViewModel.Separator)
            {
                flyout.Items.Add(new Separator());
                continue;
            }
            if (!vm.Commands.TryGet(id, out _))
                continue;
            var keys = vm.KeyMap.GesturesOf(id);
            var item = new MenuItem
            {
                Header = vm.CommandTitle(id),
                InputGesture = keys.Count > 0 && !keys[0].Contains(' ', StringComparison.Ordinal) ? TryGesture(keys[0]) : null,
                Icon = CommandIcons.Of(id) is { } icon ? new Material.Icons.Avalonia.MaterialIcon { Kind = icon } : null,
                Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(async () =>
                {
                    await vm.ExecuteAsync(id);
                    FocusActivePanel();
                }),
            };
            flyout.Items.Add(item);
        }
        return flyout;
    }

    /// <summary>The toggle buttons follow the state, the others whether their command can run now.</summary>
    private void RefreshRibbon()
    {
        if (_vm is not { } vm)
            return;
        foreach (var (id, button) in _ribbonButtons)
        {
            if (button is RiceRibbonToggleButton toggle)
                toggle.IsChecked = vm.IsChecked(id) ?? false;
            if (vm.Commands.TryGet(id, out var command))
                button.IsEnabled = command.CanExecute(vm);
        }
    }

    private static KeyGesture? TryGesture(string text)
    {
        try
        {
            return KeyGesture.Parse(text.Replace("Backslash", "OemBackslash", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>U04: the function key bar from settings.json (FunctionBar), or the built-in one.</summary>
    private void BuildFunctionBar()
    {
        if (_vm is not { Settings.App.FunctionBar: { Count: > 0 } buttons })
            return;
        FunctionBar.Children.Clear();
        foreach (var b in buttons)
        {
            var button = new Button { Content = b.Label, Tag = b.Command };
            button.Click += OnFunctionClick;
            FunctionBar.Children.Add(button);
        }
    }

    /// <summary>U06: the zoom scales the panels' and the terminal's text.</summary>
    private void ApplyZoom()
    {
        if (_vm is null)
            return;
        LeftSideView.FontSize = _vm.PanelFontSize;
        RightSideView.FontSize = _vm.PanelFontSize;
    }

    /// <summary>The panels hide their file icons under the "noicons" class.</summary>
    private void ApplyFileIcons()
    {
        if (_vm is null)
            return;
        LeftSideView.Classes.Set("noicons", !_vm.ShowFileIcons);
        RightSideView.Classes.Set("noicons", !_vm.ShowFileIcons);
    }

    private PanelSideView PassiveSideView => _vm?.ActiveSide == _vm?.RightSide ? LeftSideView : RightSideView;

    private void FocusTree() => PassiveSideView.TreeView.FocusTree();

    /// <summary>Keys while the tree panel has the keyboard: it keeps its arrows; Tab returns, Esc closes it.</summary>
    private bool HandleTreeKey(KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused
            || focused.FindAncestorOfType<TreePanelView>(includeSelf: true) is null)
            return false;
        if (e.Key == Key.Tab)
        {
            FocusActivePanel();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm!.ClosePreview(_vm.PassiveSide);
            FocusActivePanel();
            e.Handled = true;
        }
        else if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0)
        {
            return false; // shortcuts still work
        }
        return true;
    }

    private bool TreeHasFocus =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual v && v.FindAncestorOfType<TreePanelView>(includeSelf: true) != null;

    private void FocusPathEditor() => ActiveView.FocusPathEditor();

    private void ShowNotice(string message) => RiceToast.ShowError(Loc.T("Error"), message, null!, this);

    private void ShowInfo(string message) => RiceToast.ShowInfo("RavenCommander", message, null!, this);

    private bool _suppressTextInput;

    /// <summary>P06: typed text goes to the active panel's quick search (unless a key binding consumed the key).</summary>
    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (_vm is null || _suppressTextInput || Ribbon.AreKeyTipsShown || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
            return;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or TerminalView || TreeHasFocus)
            return;
        if (_vm.Typing == TypingMode.CommandLine)
        {
            _vm.TypeIntoCommandLine(e.Text);
            e.Handled = true;
            return;
        }
        _vm.Active.TypeQuickSearch(e.Text);
        ActiveView.ScrollCursorIntoView();
        e.Handled = true;
    }

    /// <summary>Keys while typing a quick search: Esc ends it (and clears a filter), Backspace edits it; others end it.</summary>
    private bool HandleQuickSearchKey(KeyEventArgs e)
    {
        var panel = _vm!.Active;
        if (!panel.IsQuickSearching)
        {
            if (e.Key == Key.Escape && panel.Model.Filter != null)
            {
                panel.EndQuickSearch(clearFilter: true);
                return true;
            }
            return false;
        }
        switch (e.Key)
        {
            case Key.Escape:
                panel.EndQuickSearch(clearFilter: true);
                return true;
            case Key.Back:
                panel.BackspaceQuickSearch();
                return true;
            case Key.F3 when e.KeyModifiers == KeyModifiers.None:
                panel.NextQuickMatch();
                ActiveView.ScrollCursorIntoView();
                return true;
            default:
                if (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && GestureText.From(e.Key, KeyModifiers.None) is { Length: 1 })
                    return false; // a character: TextInput follows
                panel.EndQuickSearch(clearFilter: false);
                return false;
        }
    }

    /// <summary>F9 (TC profile): the key tips of the ribbon; while they show, the keys belong to the ribbon.</summary>
    private void ShowRibbonKeyTips()
    {
        Ribbon.IsKeyTipsEnabled = true;
        Ribbon.ShowKeyTips();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (Ribbon.AreKeyTipsShown)
            return;
        if (_vm is null || e.Handled)
            return;
        // Text input keeps its own keys; only the panel switch and global bindings apply there.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is TerminalView)
        {
            // the terminal gets every key, except Ctrl+O that brings the panels back
            if (e.Key == Key.O && e.KeyModifiers == KeyModifiers.Control)
            {
                _vm.ToggleTerminal();
                e.Handled = true;
            }
            return;
        }
        var inText = focused is TextBox;
        if (inText || HandleTreeKey(e))
            return;
        _suppressTextInput = false;
        if (HandleQuickSearchKey(e))
        {
            e.Handled = true;
            return;
        }
        var gesture = GestureText.From(e.Key, e.KeyModifiers);
        if (gesture is null)
            return;
        // the panel the user clicked into becomes active before its keys are handled
        if (e.Source is Visual v && v.FindAncestorOfType<PanelView>(includeSelf: true) is { DataContext: PanelViewModel p })
            _vm.Activate(p);
        if (_vm.TryHandleGesture(gesture, DefaultKeyMap.PanelContext))
        {
            e.Handled = true;
            // only keys without Ctrl/Alt also produce text (Space, Num+, ...): drop that text
            _suppressTextInput = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0;
            if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Insert)
                ActiveView.ScrollCursorIntoView();
        }
    }

    private async void OnFunctionClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Button { Tag: string id })
            return;
        await _vm.ExecuteAsync(id);
        FocusActivePanel();
    }
}
