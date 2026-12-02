using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using RavenCommander.Core.Terminal;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>
/// U03: draws a <see cref="VtScreen"/> (monospace grid, colors, cursor) and sends keys and text to the
/// terminal. Nerd Font icons come from the bundled font, fitted to the grid. The mouse wheel scrolls back; Ctrl+Shift+C / Ctrl+Shift+V copy the screen text and paste.
/// </summary>
public sealed class TerminalView : Control
{
    private static readonly Typeface Mono = new("monospace");
    private static readonly uint[] Palette16 =
    [
        0x000000, 0xCD3131, 0x0DBC79, 0xE5E510, 0x2472C8, 0xBC3FBC, 0x11A8CD, 0xE5E5E5,
        0x666666, 0xF14C4C, 0x23D18B, 0xF5F543, 0x3B8EEA, 0xD670D6, 0x29B8DB, 0xFFFFFF,
    ];

    public static readonly StyledProperty<double> FontSizeProperty = AvaloniaProperty.Register<TerminalView, double>(nameof(FontSize), 13);

    /// <summary>The outlines of the icons drawn so far, at <see cref="IconEm"/>.</summary>
    private readonly Dictionary<string, (Geometry Outline, double LineHeight)> _icons = [];
    private readonly List<(int Column, string Text, Color Color, bool Wide)> _rowIcons = [];
    private const double IconEm = 100;

    private Size _cell;
    private bool _invalidatePosted;
    private int _scrollOffset;
    private TerminalViewModel? _terminal;

    public TerminalView()
    {
        Focusable = true;
        ClipToBounds = true;
        UpdateCell();
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_terminal != null)
            _terminal.ScreenChanged -= OnScreenChanged;
        _terminal = DataContext as TerminalViewModel;
        if (_terminal != null)
        {
            _terminal.ScreenChanged += OnScreenChanged;
            ResizeTerminal(Bounds.Size);
        }
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty)
        {
            UpdateCell();
            ResizeTerminal(Bounds.Size);
            InvalidateVisual();
        }
    }

    private void UpdateCell()
    {
        var text = new FormattedText("W", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, FontSize, Brushes.White);
        _cell = new Size(Math.Max(1, text.WidthIncludingTrailingWhitespace), Math.Max(1, text.Height));
    }

    /// <summary>The screen changes on the pty's thread: one repaint per UI frame.</summary>
    private void OnScreenChanged()
    {
        if (_invalidatePosted)
            return;
        _invalidatePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _invalidatePosted = false;
            _scrollOffset = 0;
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ResizeTerminal(e.NewSize);
    }

    private void ResizeTerminal(Size size)
    {
        if (_terminal is null || size.Width <= 0 || size.Height <= 0)
            return;
        _terminal.Resize((int)(size.Width / _cell.Width), (int)(size.Height / _cell.Height));
    }

    private static Color ToColor(int value, bool foreground)
    {
        if (value < 0)
            return foreground ? Color.FromRgb(0xE0, 0xE0, 0xE0) : Color.FromRgb(0x1E, 0x1E, 0x1E);
        if (value >= 0x1000000)
            return Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        if (value < 16)
        {
            var rgb = Palette16[value];
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        if (value < 232)
        {
            var v = value - 16;
            byte Level(int n) => (byte)(n == 0 ? 0 : 55 + n * 40);
            return Color.FromRgb(Level(v / 36), Level(v / 6 % 6), Level(v % 6));
        }
        var gray = (byte)(8 + (value - 232) * 10);
        return Color.FromRgb(gray, gray, gray);
    }

    private static Color TextColor(Cell cell)
    {
        var inverse = cell.Style.HasFlag(CellStyle.Inverse);
        var color = ToColor(inverse ? cell.Background : cell.Foreground, !inverse);
        return cell.Style.HasFlag(CellStyle.Dim) ? Color.FromArgb(0xA0, color.R, color.G, color.B) : color;
    }

    /// <summary>Private use characters: the icons of the Nerd Fonts.</summary>
    private static bool IsIcon(Cell cell) => cell.Low != '\0' || cell.Char is >= '\uE000' and <= '\uF8FF';

    /// <summary>Powerline separators: they fill their cell so that they join the colored segments next to them.</summary>
    private static bool IsSeparator(string icon) => icon[0] is >= '\uE0B0' and <= '\uE0BF';

    /// <summary>Draws an icon in its cell; a wide one may use the next cell too when that is empty.</summary>
    private void DrawIcon(DrawingContext context, string icon, Point origin, bool wide, IBrush brush)
    {
        if (!_icons.TryGetValue(icon, out var glyph))
        {
            var font = Application.Current?.FindResource("FileIconFont") as FontFamily ?? Mono.FontFamily;
            var text = new FormattedText(icon, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(font), IconEm, Brushes.White);
            _icons[icon] = glyph = (text.BuildGeometry(default) ?? new StreamGeometry(), text.Height);
        }
        var ink = glyph.Outline.Bounds;
        if (ink.Width <= 0 || ink.Height <= 0)
            return;
        Matrix transform;
        if (IsSeparator(icon))
        {
            transform = Matrix.CreateTranslation(-ink.X, -ink.Y)
                * Matrix.CreateScale(_cell.Width / ink.Width, _cell.Height / ink.Height)
                * Matrix.CreateTranslation(origin.X, origin.Y);
        }
        else
        {
            var room = wide ? 2 * _cell.Width : _cell.Width;
            var scale = Math.Min(FontSize / IconEm, Math.Min(room / ink.Width, _cell.Height / ink.Height));
            // centered in the cell; an icon wider than that starts at its left edge
            var x = origin.X + Math.Max(0, (_cell.Width - ink.Width * scale) / 2);
            var y = origin.Y + (_cell.Height - glyph.LineHeight * scale) / 2 + ink.Y * scale;
            y = Math.Clamp(y, origin.Y, origin.Y + _cell.Height - ink.Height * scale);
            transform = Matrix.CreateTranslation(-ink.X, -ink.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y);
        }
        using (context.PushTransform(transform))
            context.DrawGeometry(brush, null, glyph.Outline);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(ToColor(-1, false)), new Rect(Bounds.Size));
        if (_terminal is null)
            return;
        lock (_terminal.Gate)
        {
            var screen = _terminal.Screen;
            var scrollback = screen.Scrollback;
            for (var row = 0; row < screen.Rows; row++)
            {
                // with a scroll offset the top rows come from the scrollback
                var source = row - _scrollOffset;
                Cell[]? line = null;
                if (source < 0)
                {
                    var index = scrollback.Count + source;
                    if (index < 0)
                        continue;
                    line = scrollback[index];
                }
                var y = row * _cell.Height;
                var column = 0;
                var columns = line?.Length ?? screen.Columns;
                while (column < Math.Min(columns, screen.Columns))
                {
                    var first = line != null ? line[column] : screen[source, column];
                    var start = column;
                    var text = new System.Text.StringBuilder();
                    while (column < Math.Min(columns, screen.Columns))
                    {
                        var c = line != null ? line[column] : screen[source, column];
                        if (c.Foreground != first.Foreground || c.Background != first.Background || c.Style != first.Style)
                            break;
                        if (IsIcon(c))
                        {
                            // drawn after the row: an icon may reach over the background of the next cell
                            var next = column + 1 >= Math.Min(columns, screen.Columns) ? default(Cell?)
                                : line != null ? line[column + 1] : screen[source, column + 1];
                            _rowIcons.Add((column, c.Low == '\0' ? c.Char.ToString() : new string([c.Char, c.Low]),
                                TextColor(c), next is { Char: ' ' or '\0' }));
                            text.Append(' ');
                        }
                        else
                            text.Append(c.Char == '\0' ? ' ' : c.Char);
                        column++;
                    }
                    var inverse = first.Style.HasFlag(CellStyle.Inverse);
                    var bg = ToColor(inverse ? first.Foreground : first.Background, inverse);
                    if (first.Background >= 0 || inverse)
                        context.FillRectangle(new SolidColorBrush(bg), new Rect(start * _cell.Width, y, (column - start) * _cell.Width, _cell.Height));
                    var runText = text.ToString();
                    if (runText.Trim().Length == 0)
                        continue;
                    var formatted = new FormattedText(runText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(Mono.FontFamily, first.Style.HasFlag(CellStyle.Italic) ? FontStyle.Italic : FontStyle.Normal,
                            first.Style.HasFlag(CellStyle.Bold) ? FontWeight.Bold : FontWeight.Normal),
                        FontSize, new SolidColorBrush(TextColor(first)));
                    if (first.Style.HasFlag(CellStyle.Underline))
                        formatted.SetTextDecorations(TextDecorations.Underline);
                    context.DrawText(formatted, new Point(start * _cell.Width, y));
                }
                foreach (var icon in _rowIcons)
                    DrawIcon(context, icon.Text, new Point(icon.Column * _cell.Width, y), icon.Wide, new SolidColorBrush(icon.Color));
                _rowIcons.Clear();
            }
            if (screen.CursorVisible && _scrollOffset == 0)
            {
                var rect = new Rect(screen.CursorColumn * _cell.Width, (screen.CursorRow + 1) * _cell.Height - 2, _cell.Width, 2);
                context.FillRectangle(IsFocused ? Brushes.LightGray : Brushes.Gray, IsFocused ? new Rect(rect.X, rect.Y - _cell.Height + 2, rect.Width, _cell.Height) : rect);
            }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_terminal is null || _terminal.Screen.IsAlternateScreen)
            return;
        _scrollOffset = Math.Clamp(_scrollOffset + (e.Delta.Y > 0 ? 3 : -3), 0, _terminal.Screen.Scrollback.Count);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_terminal is null)
            return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (ctrl && shift && e.Key == Key.V && clipboard != null)
        {
            if (await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard) is { } text)
                _terminal.Paste(text);
            e.Handled = true;
            return;
        }
        if (ctrl && shift && e.Key == Key.C && clipboard != null)
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, _terminal.ScreenText);
            e.Handled = true;
            return;
        }
        var name = GestureText.From(e.Key, KeyModifiers.None);
        if (name is null)
            return;
        if (_terminal.Screen.KeySequence(name, ctrl, alt, shift) is { } sequence)
        {
            _terminal.Send(sequence);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_terminal != null && !string.IsNullOrEmpty(e.Text))
        {
            _terminal.Send(e.Text);
            e.Handled = true;
        }
    }
}
