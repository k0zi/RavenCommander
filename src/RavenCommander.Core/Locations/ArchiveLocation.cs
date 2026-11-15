using System.Collections.Immutable;

namespace RavenCommander.Core.Locations;

/// <summary>A location inside an archive: the archive file (in its outer location) and the inner path.</summary>
public sealed record ArchiveLocation(FileRef Archive, ImmutableArray<FileName> InnerPath);
