using RavenCommander.Core.Localization;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;

namespace RavenCommander.Desktop.ViewModels;

public sealed partial class PanelRowViewModel(PanelItem item) : ObservableObject
{
    public PanelItem Item { get; } = item;

    /// <summary>Selected (marked) for an operation; independent from the cursor.</summary>
    [ObservableProperty]
    public partial bool IsMarked { get; set; }

    /// <summary>Size of a directory's tree once computed (Space), shown instead of &lt;DIR&gt;.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial long? DirectorySize { get; set; }

    /// <summary>P06: the color rules of the panel; the row's color is looked up on first use.</summary>
    public ColorRuleSet? ColorRules { get; init; }

    private string? _ruleColor;
    private bool _ruleColorKnown;

    /// <summary>
    /// P06: color from the first matching color rule ("#RRGGBB"), or null for the theme color.
    /// Matched lazily: the list is virtualized, so a large directory only matches the rows it shows.
    /// </summary>
    public string? RuleColor
    {
        get
        {
            if (!_ruleColorKnown)
            {
                _ruleColor = ColorRules?.ColorOf(Item);
                _ruleColorKnown = true;
            }
            return _ruleColor;
        }
    }

    public Avalonia.Media.IBrush? RuleBrush => RuleColor is { } c ? BrushOf(c) : null;

    /// <summary>The row has a rule color; the others take the theme foreground.</summary>
    public bool HasRuleBrush => RuleBrush is not null;

    private static readonly Dictionary<string, Avalonia.Media.IBrush?> Brushes = [];

    private static Avalonia.Media.IBrush? BrushOf(string color)
    {
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(color, out var brush))
                Brushes[color] = brush = Avalonia.Media.Color.TryParse(color, out var c) ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c) : null;
            return brush;
        }
    }

    public Func<uint, uint, string>? OwnerNames { get; init; }

    /// <summary>The directory of the row, for the thumbnail view (P04).</summary>
    public Location? Directory { get; init; }

    private Avalonia.Media.Imaging.Bitmap? _thumbnail;
    private bool _thumbnailRequested;

    /// <summary>P04: a small picture of an image file, decoded on first use (the icon is shown until then).</summary>
    public Avalonia.Media.Imaging.Bitmap? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested && Directory is { } dir && !Item.IsParentLink && ThumbnailCache.CanShow(dir, Item.Entry))
            {
                _thumbnailRequested = true;
                var real = Item.RefIn(dir);
                _thumbnail = ThumbnailCache.Get(real.DisplayPath, Item.Entry, image => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _thumbnail = image;
                    OnPropertyChanged(nameof(Thumbnail));
                    OnPropertyChanged(nameof(HasThumbnail));
                }));
            }
            return _thumbnail;
        }
    }

    public bool HasThumbnail => Thumbnail is not null;

    private FileIcon? _icon;

    private FileIcon FileIcon => _icon ??= FileIcons.Of(Item);

    /// <summary>The Nerd Font glyph before the name (and on a tile without a picture).</summary>
    public string Icon => FileIcon.Glyph;

    /// <summary>The color of the file type; color rules, marks and broken links override it in the view.</summary>
    public Avalonia.Media.IBrush? IconBrush => BrushOf(FileIcon.Color);

    /// <summary>ls-style permissions (P04 column).</summary>
    public string ModeText => Item.IsParentLink ? string.Empty : PreviewViewModel.ModeString(Item.Entry);

    public string OwnerText => Item.IsParentLink || OwnerNames is null ? string.Empty : OwnerNames(Item.Entry.Uid, Item.Entry.Gid);

    /// <summary>Full name for the brief view.</summary>
    public string FullName => Item.Name.Display;

    public bool IsDirectory => Item.IsDirectoryLike;
    public bool IsLink => Item.Entry.IsSymbolicLink;
    public bool IsBrokenLink => Item.Entry.IsBrokenLink;
    public bool IsHidden => !Item.IsParentLink && Item.Entry.IsHidden;
    public bool HasInvalidName => !Item.Name.IsValidUtf8;

    public string Name
    {
        get
        {
            if (Item.IsParentLink || Item.IsDirectoryLike)
                return Item.Name.Display;
            var ext = Item.Name.Extension;
            return ext.Length == 0 ? Item.Name.Display : Item.Name.Display[..^(ext.Length + 1)];
        }
    }

    public string Extension => Item.IsParentLink || Item.IsDirectoryLike ? string.Empty : Item.Name.Extension;

    public string SizeText => Item switch
    {
        { IsParentLink: true } => Loc.T("<UP>"),
        { Entry.IsBrokenLink: true } => Loc.T("<BROKEN>"),
        { Entry.IsSymbolicLink: true, IsDirectoryLike: true } => "<LINK>",
        { IsDirectoryLike: true } when DirectorySize is { } size => size.ToString("N0", CultureInfo.CurrentCulture),
        { IsDirectoryLike: true } => "<DIR>",
        _ => Item.Entry.Kind switch
        {
            FileKind.Fifo => "<FIFO>",
            FileKind.Socket => "<SOCK>",
            FileKind.BlockDevice or FileKind.CharacterDevice => "<DEV>",
            _ => Item.Entry.Size.ToString("N0", CultureInfo.CurrentCulture),
        },
    };

    public string DateText => Item.IsParentLink
        ? string.Empty
        : Item.Entry.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

    /// <summary>
    /// U06: what a screen reader says for the row (the list item's accessible name): name, kind or size,
    /// date and the mark.
    /// </summary>
    public string AccessibleText
    {
        get
        {
            if (Item.IsParentLink)
                return Loc.T("Parent directory (..)");
            var kind = Item switch
            {
                { Entry.IsBrokenLink: true } => Loc.T("broken link"),
                { Entry.IsSymbolicLink: true, IsDirectoryLike: true } => Loc.T("link to directory"),
                { IsDirectoryLike: true } => DirectorySize is { } s ? Loc.F("directory, {0} bytes", s.ToString("N0", CultureInfo.CurrentCulture)) : Loc.T("directory"),
                { Entry.IsSymbolicLink: true } => Loc.F("link, {0} bytes", Item.Entry.Size.ToString("N0", CultureInfo.CurrentCulture)),
                _ => Loc.P("{0} byte|{0} bytes", Item.Entry.Size, Item.Entry.Size.ToString("N0", CultureInfo.CurrentCulture)),
            };
            return $"{Item.Name.Display}, {kind}, {DateText}{(IsMarked ? Loc.T(", marked") : string.Empty)}";
        }
    }

    /// <summary>The list item's automation peer reads this (Avalonia falls back to ToString for non-text content).</summary>
    public override string ToString() => AccessibleText;

    public string Tooltip => Item.Entry.LinkTarget is { } t
        ? $"→ {System.Text.Encoding.UTF8.GetString(t)}"
        : Item.Name.Display;
}
