namespace RavenCommander.Core.Locations;

/// <summary>Identifier of a file system provider, e.g. "local", "sftp", "zip".</summary>
public readonly record struct ProviderId(string Value)
{
    public static readonly ProviderId Local = new("local");
    public override string ToString() => Value;
}
