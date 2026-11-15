using RavenCommander.Core.Localization;
using System.Text;
using RavenCommander.Core;
using Tmds.DBus.Protocol;

namespace RavenCommander.Network;

/// <summary>Where connection passwords are kept between runs.</summary>
public interface ISecretStore
{
    Task<string?> LookupAsync(RemoteProfile profile);
    Task StoreAsync(RemoteProfile profile, string secret);
    Task ClearAsync(RemoteProfile profile);
}

/// <summary>
/// N03: passwords in the desktop keyring through the Secret Service D-Bus API (gnome-keyring, KWallet,
/// KeePassXC), as libsecret does: items carry the attributes application=ravencommander, protocol, server,
/// user, port. A plain session is used (the session bus is private to the user).
/// </summary>
[Requirement("N03")]
public sealed class SecretServiceStore(string application = "ravencommander") : ISecretStore, IDisposable
{
    private const string Service = "org.freedesktop.secrets";
    private const string ServicePath = "/org/freedesktop/secrets";
    private const string ServiceInterface = "org.freedesktop.Secret.Service";
    private DBusConnection? _connection;
    private string? _session;

    private delegate void Write(ref MessageWriter writer);

    /// <summary>Builds a method call (MessageWriter is a ref struct and cannot live across awaits).</summary>
    private static MessageBuffer Call(DBusConnection connection, string path, string iface, string member, string? signature, Write? body = null)
    {
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Service, path, iface, member, signature, MessageFlags.None);
            body?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private Dictionary<string, string> Attributes(RemoteProfile p) => new()
    {
        ["application"] = application,
        ["protocol"] = p.Scheme,
        ["server"] = p.Host,
        ["user"] = p.User,
        ["port"] = p.EffectivePort.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private async Task<(DBusConnection Connection, string Session)> OpenAsync()
    {
        if (_connection != null && _session != null)
            return (_connection, _session);
        var address = DBusAddress.Session ?? throw new InvalidOperationException(Loc.T("No D-Bus session bus."));
        var connection = new DBusConnection(address);
        await connection.ConnectAsync().ConfigureAwait(false);
        var message = Call(connection, ServicePath, ServiceInterface, "OpenSession", "sv", static (ref MessageWriter w) =>
        {
            w.WriteString("plain");
            w.WriteVariantString(string.Empty);
        });
        var session = await connection.CallMethodAsync(message, static (m, _) =>
        {
            var reader = m.GetBodyReader();
            reader.ReadVariantValue();
            return reader.ReadObjectPathAsString();
        }, null).ConfigureAwait(false);
        _connection = connection;
        _session = session;
        return (connection, session);
    }

    private async Task<(string[] Unlocked, string[] Locked)> SearchAsync(DBusConnection connection, Dictionary<string, string> attributes)
    {
        var message = Call(connection, ServicePath, ServiceInterface, "SearchItems", "a{ss}", (ref MessageWriter w) => WriteStringDictionary(ref w, attributes));
        return await connection.CallMethodAsync(message, static (m, _) =>
        {
            var reader = m.GetBodyReader();
            return (reader.ReadArrayOfObjectPath().Select(p => p.ToString()).ToArray(), reader.ReadArrayOfObjectPath().Select(p => p.ToString()).ToArray());
        }, null).ConfigureAwait(false);
    }

    private static void WriteStringDictionary(ref MessageWriter writer, Dictionary<string, string> values)
    {
        var start = writer.WriteDictionaryStart();
        foreach (var (key, value) in values)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString(key);
            writer.WriteString(value);
        }
        writer.WriteDictionaryEnd(start);
    }

    /// <summary>Unlocks items (the keyring may show its own password prompt); returns false when the user declined.</summary>
    private async Task<bool> UnlockAsync(DBusConnection connection, string[] items)
    {
        if (items.Length == 0)
            return true;
        var paths = items.Select(i => new ObjectPath(i)).ToArray();
        var message = Call(connection, ServicePath, ServiceInterface, "Unlock", "ao", (ref MessageWriter w) => w.WriteArray(paths));
        var prompt = await connection.CallMethodAsync(message, static (m, _) =>
        {
            var reader = m.GetBodyReader();
            reader.ReadArrayOfObjectPath();
            return reader.ReadObjectPathAsString();
        }, null).ConfigureAwait(false);
        return prompt == "/" || await PromptAsync(connection, prompt).ConfigureAwait(false);
    }

    private static async Task<bool> PromptAsync(DBusConnection connection, string prompt)
    {
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await connection.WatchSignalAsync(Service, prompt, "org.freedesktop.Secret.Prompt", "Completed",
            static (m, _) => !m.GetBodyReader().ReadBool(), (Notification<bool> n) =>
            {
                if (n.Exception != null)
                    completed.TrySetException(n.Exception);
                else if (n.HasValue)
                    completed.TrySetResult(n.Value);
            }, ObserverFlags.None, false, null).ConfigureAwait(false);
        await connection.CallMethodAsync(Call(connection, prompt, "org.freedesktop.Secret.Prompt", "Prompt", "s",
            static (ref MessageWriter w) => w.WriteString(string.Empty))).ConfigureAwait(false);
        return await completed.Task.WaitAsync(TimeSpan.FromMinutes(5)).ConfigureAwait(false);
    }

    public async Task<string?> LookupAsync(RemoteProfile profile)
    {
        var (connection, session) = await OpenAsync().ConfigureAwait(false);
        var (unlocked, locked) = await SearchAsync(connection, Attributes(profile)).ConfigureAwait(false);
        var items = unlocked.Concat(locked).ToArray();
        if (items.Length == 0)
            return null;
        if (locked.Length > 0 && !await UnlockAsync(connection, locked).ConfigureAwait(false))
            return null;
        return await GetSecretAsync(connection, items[0], session).ConfigureAwait(false);
    }

    private static async Task<string?> GetSecretAsync(DBusConnection connection, string item, string session)
    {
        var message = Call(connection, item, "org.freedesktop.Secret.Item", "GetSecret", "o", (ref MessageWriter w) => w.WriteObjectPath(session));
        return await connection.CallMethodAsync(message, static (m, _) =>
        {
            var reader = m.GetBodyReader();
            reader.AlignStruct();
            reader.ReadObjectPath();
            reader.ReadArrayOfByte(); // parameters (empty for a plain session)
            var value = reader.ReadArrayOfByte();
            return Encoding.UTF8.GetString(value);
        }, null).ConfigureAwait(false);
    }

    public async Task StoreAsync(RemoteProfile profile, string secret)
    {
        var (connection, session) = await OpenAsync().ConfigureAwait(false);
        const string collection = "/org/freedesktop/secrets/aliases/default";
        var label = $"RavenCommander: {profile.Root}";
        var attributes = Attributes(profile);
        var message = Call(connection, collection, "org.freedesktop.Secret.Collection", "CreateItem", "a{sv}(oayays)b", (ref MessageWriter writer) =>
        {
            var props = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("org.freedesktop.Secret.Item.Label");
            writer.WriteVariantString(label);
            writer.WriteDictionaryEntryStart();
            writer.WriteString("org.freedesktop.Secret.Item.Attributes");
            writer.WriteSignature("a{ss}");
            WriteStringDictionary(ref writer, attributes);
            writer.WriteDictionaryEnd(props);
            writer.WriteStructureStart();
            writer.WriteObjectPath(session);
            writer.WriteArray(Array.Empty<byte>());
            writer.WriteArray(Encoding.UTF8.GetBytes(secret));
            writer.WriteString("text/plain; charset=utf8");
            writer.WriteBool(true); // replace an item with the same attributes
        });
        var prompt = await connection.CallMethodAsync(message, static (m, _) =>
        {
            var reader = m.GetBodyReader();
            reader.ReadObjectPath();
            return reader.ReadObjectPathAsString();
        }, null).ConfigureAwait(false);
        if (prompt != "/" && !await PromptAsync(connection, prompt).ConfigureAwait(false))
            throw new InvalidOperationException(Loc.T("The keyring did not allow saving."));
    }

    public async Task ClearAsync(RemoteProfile profile)
    {
        var (connection, _) = await OpenAsync().ConfigureAwait(false);
        var (unlocked, locked) = await SearchAsync(connection, Attributes(profile)).ConfigureAwait(false);
        foreach (var item in unlocked.Concat(locked))
        {
            var prompt = await connection.CallMethodAsync(Call(connection, item, "org.freedesktop.Secret.Item", "Delete", null),
                static (m, _) => m.GetBodyReader().ReadObjectPathAsString(), null).ConfigureAwait(false);
            if (prompt != "/")
                await PromptAsync(connection, prompt).ConfigureAwait(false);
        }
    }

    public void Dispose() => _connection?.Dispose();
}

/// <summary>Passwords only for this run (when no keyring is available or the user does not want one).</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = [];

    public Task<string?> LookupAsync(RemoteProfile profile) => Task.FromResult(_secrets.GetValueOrDefault(profile.Root));

    public Task StoreAsync(RemoteProfile profile, string secret)
    {
        _secrets[profile.Root] = secret;
        return Task.CompletedTask;
    }

    public Task ClearAsync(RemoteProfile profile)
    {
        _secrets.Remove(profile.Root);
        return Task.CompletedTask;
    }
}
