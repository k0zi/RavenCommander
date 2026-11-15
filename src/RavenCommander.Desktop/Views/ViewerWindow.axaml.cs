using RavenCommander.Core.Localization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Core.Text;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>V01/V02: the viewer window (F3); the keys follow TC's Lister where they can.</summary>
public partial class ViewerWindow : RiceWindow
{
    private const double LineHeight = 18;
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _lastFind = string.Empty;

    public ViewerWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        LinesView.SizeChanged += (_, _) => UpdatePageSize();
        LinesView.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (Vm is { } vm)
            {
                if (e.Delta.Y > 0)
                    vm.LineUp(3);
                else
                    vm.LineDown(3);
                UpdateScroll();
            }
        }, RoutingStrategies.Tunnel);
        _follow.Tick += (_, _) =>
        {
            Vm?.Tick();
            UpdateScroll();
        };
        _follow.Start();
        Closed += (_, _) =>
        {
            _follow.Stop();
            Vm?.Dispose();
        };
    }

    private ViewerViewModel? Vm => DataContext as ViewerViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.PropertyChanged += (_, a) =>
            {
                if (a.PropertyName is nameof(ViewerViewModel.Mode) or nameof(ViewerViewModel.ImageData))
                    ApplyMode();
            };
            ApplyMode();
        }
    }

    private void ApplyMode()
    {
        if (Vm is not { } vm)
            return;
        TextHost.IsVisible = vm.Mode is ViewerMode.Text or ViewerMode.Hex;
        MarkdownView.IsVisible = vm.Mode == ViewerMode.Markdown;
        ImageView.IsVisible = vm.Mode == ViewerMode.Image;
        if (vm.Mode == ViewerMode.Image && vm.ImageData is { } data)
        {
            try
            {
                using var stream = new MemoryStream(data);
                ImageView.Source = new Bitmap(stream);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
            {
                ImageView.Source = null;
            }
        }
        UpdatePageSize();
    }

    private void UpdatePageSize()
    {
        if (Vm is not { } vm)
            return;
        var lines = Math.Max(1, (int)(LinesView.Bounds.Height / LineHeight));
        if (lines != vm.PageLines)
        {
            vm.PageLines = lines;
            vm.Refresh();
        }
        UpdateScroll();
    }

    private void UpdateScroll()
    {
        if (Vm is { Length: > 0 } vm)
            Scroll.Value = 1000.0 * vm.Top / vm.Length;
    }

    private void OnScroll(object? sender, ScrollEventArgs e) => Vm?.ScrollTo(e.NewValue / 1000.0);

    private RiceDialogService Dialogs => new(this);

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || e.Source is TextBox)
            return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape:
            case Key.F10:
                Close();
                return;
            case Key.Down: vm.LineDown(); break;
            case Key.Up: vm.LineUp(); break;
            case Key.PageDown:
            case Key.Space: vm.PageDown(); break;
            case Key.PageUp: vm.PageUp(); break;
            case Key.Home: vm.Home(); break;
            case Key.End: vm.End(); break;
            case Key.H: vm.ToggleHex(); break;
            case Key.T: await vm.ToggleSourceAsync(); break;
            case Key.W: vm.Wrap = !vm.Wrap; break;
            case Key.F when !ctrl: vm.Follow = !vm.Follow; vm.Refresh(); break;
            case Key.N: await vm.NextFileAsync(1); break;
            case Key.P: await vm.NextFileAsync(-1); break;
            case Key.G when ctrl:
                if (await Dialogs.PromptAsync(Loc.T("Go to"), Loc.T("Line number, 0x… byte offset or percentage (50%):"), string.Empty) is { } where && !vm.GoTo(where))
                    vm.Refresh();
                break;
            case Key.F7:
            case Key.F when ctrl:
                await FindAsync(vm);
                break;
            case Key.F3:
                if (!vm.FindNext(backward: shift) && vm.LastSearch.Length == 0)
                    await FindAsync(vm);
                break;
            case Key.E:
                var encodings = TextEncodings.Common;
                if (await Dialogs.ChooseAsync(Loc.T("Encoding"), Loc.T("Character encoding:"), encodings, Math.Max(0, encodings.ToList().IndexOf(vm.Encoding.WebName))) is { } i)
                    vm.SetEncoding(encodings[i]);
                break;
            case Key.B when ctrl:
                vm.AddBookmark();
                break;
            case Key.B when alt:
                if (vm.Bookmarks.Count > 0 && await Dialogs.ChooseAsync(Loc.T("Bookmarks"), Loc.T("Go to:"), vm.BookmarkTexts()) is { } b)
                    vm.GoToOffset(vm.Bookmarks[b]);
                break;
            default:
                e.Handled = false;
                return;
        }
        UpdateScroll();
    }

    private async Task FindAsync(ViewerViewModel vm)
    {
        var result = await Dialogs.PromptWithOptionAsync(Loc.T("Search"), Loc.T("Text to find (bytes in hex mode: 4D 5A):"), _lastFind, Loc.T("Case sensitive"), false);
        if (result is not { } r || r.Text.Length == 0)
            return;
        _lastFind = r.Text;
        try
        {
            if (!vm.Find(r.Text, hex: vm.Mode == ViewerMode.Hex, caseSensitive: r.Option))
                await Dialogs.ConfirmAsync(Loc.T("Search"), Loc.F("No more matches: {0}", r.Text));
        }
        catch (ArgumentException ex)
        {
            await Dialogs.ConfirmAsync(Loc.T("Search"), ex.Message);
        }
    }
}
