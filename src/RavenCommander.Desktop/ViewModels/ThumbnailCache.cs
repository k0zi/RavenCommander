using Avalonia.Media.Imaging;
using RavenCommander.Core;
using RavenCommander.Core.Locations;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>
/// P04: small pictures of image files for the thumbnail view, decoded in the background at tile width and
/// kept for the most recent files (path + size + mtime, so a changed file is decoded again).
/// Only local files are read; others show their icon.
/// </summary>
[Requirement("P04")]
public static class ThumbnailCache
{
    public const int Size = 96;
    public const int Capacity = 400;
    public const long MaxFileSize = 64L << 20;
    private static readonly string[] Images = ["png", "jpg", "jpeg", "gif", "bmp", "webp", "ico"];
    private static readonly Dictionary<string, LinkedListNode<(string Key, Bitmap? Image)>> Map = [];
    private static readonly LinkedList<(string Key, Bitmap? Image)> Order = new();
    private static readonly SemaphoreSlim Decoders = new(Math.Max(1, Environment.ProcessorCount / 2));

    /// <summary>Decodes an image stream at the given width; replaceable for tests.</summary>
    public static Func<Stream, int, Bitmap?> Decode { get; set; } = (s, w) => Bitmap.DecodeToWidth(s, w);

    public static bool CanShow(Location directory, FileEntry entry) =>
        directory.Provider == ProviderId.Local && entry.Kind == FileKind.File && entry.Size is > 0 and <= MaxFileSize
        && Images.Contains(System.IO.Path.GetExtension(entry.Name.Display).TrimStart('.').ToLowerInvariant());

    /// <summary>The picture when already decoded; otherwise starts decoding and calls <paramref name="ready"/> later.</summary>
    public static Bitmap? Get(string path, FileEntry entry, Action<Bitmap?> ready)
    {
        var key = $"{path}\0{entry.Size}\0{entry.Modified.UtcTicks}";
        lock (Map)
        {
            if (Map.TryGetValue(key, out var node))
            {
                Order.Remove(node);
                Order.AddFirst(node);
                return node.Value.Image;
            }
        }
        _ = Task.Run(async () =>
        {
            Bitmap? image = null;
            await Decoders.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var stream = File.OpenRead(path);
                image = Decode(stream, Size);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
            {
                image = null; // unreadable or not really an image: the icon stays
            }
            finally
            {
                Decoders.Release();
            }
            lock (Map)
            {
                if (!Map.ContainsKey(key))
                {
                    Map[key] = Order.AddFirst((key, image));
                    while (Order.Count > Capacity)
                    {
                        Map.Remove(Order.Last!.Value.Key);
                        Order.RemoveLast();
                    }
                }
            }
            ready(image);
        });
        return null;
    }
}
