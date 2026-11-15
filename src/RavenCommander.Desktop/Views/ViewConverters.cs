using Avalonia.Data.Converters;

namespace RavenCommander.Desktop.Views;

/// <summary>Small converters of the views.</summary>
public static class ViewConverters
{
    /// <summary>true → wrap the text, false → one line.</summary>
    public static readonly IValueConverter Wrap =
        new FuncValueConverter<bool, Avalonia.Media.TextWrapping>(b => b ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap);
}
