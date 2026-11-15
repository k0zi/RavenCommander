namespace RavenCommander.Core;

/// <summary>
/// Links code or a test to a requirement identifier of the plan (e.g. "P01", "F02", "M0").
/// The parity report is generated from these attributes.
/// </summary>
[AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
public sealed class RequirementAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}
