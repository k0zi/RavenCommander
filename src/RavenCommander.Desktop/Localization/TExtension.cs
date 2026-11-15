using Avalonia.Markup.Xaml;
using RavenCommander.Core.Localization;

namespace RavenCommander.Desktop.Localization;

/// <summary>
/// U04: a text of the window in the chosen language: <c>Text="{loc:T 'Search'}"</c>. The value is read when the
/// window loads; a language change takes effect after a restart, so nothing has to re-bind.
/// </summary>
public sealed class TExtension(string text) : MarkupExtension
{
    public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
}
