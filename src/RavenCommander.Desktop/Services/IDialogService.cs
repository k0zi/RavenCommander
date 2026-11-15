using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Desktop.Services;

/// <summary>The dialogs commands need. Called on the UI thread; tests substitute scripted answers.</summary>
public interface IDialogService
{
    /// <summary>Asks for a line of text; null when cancelled. <paramref name="selectLength"/> selects only the start (e.g. the name without extension).</summary>
    Task<string?> PromptAsync(string title, string message, string initial, int? selectLength = null);

    Task<bool> ConfirmAsync(string title, string message);

    /// <summary>A prompt with one checkbox option (e.g. "relative link"); null when cancelled.</summary>
    Task<(string Text, bool Option)?> PromptWithOptionAsync(string title, string message, string initial, string option, bool optionValue);

    /// <summary>A hidden input (password, passphrase) with an optional checkbox (e.g. "save in the keyring"); null when cancelled.</summary>
    Task<(string Text, bool Option)?> PasswordAsync(string title, string message, string? option = null);

    /// <summary>Picks one item from a list; null when cancelled.</summary>
    Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> items, int selectedIndex = 0);

    /// <summary>F05: shows the properties; true when the user applied changes.</summary>
    Task<bool> EditPropertiesAsync(ViewModels.PropertiesViewModel properties);

    Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict);

    Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error);

    Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error);
}
