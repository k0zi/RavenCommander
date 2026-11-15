namespace RavenCommander.Core.Providers;

public enum FileSystemError
{
    Unknown,
    NotFound,
    AccessDenied,
    AlreadyExists,
    NotADirectory,
    IsADirectory,
    DirectoryNotEmpty,
    NoSpace,
    ReadOnly,
    CrossDevice,
    TooManyLinks,
    NameTooLong,
    NotSupported,
    Busy,
    InvalidArgument,
    Io,
}

/// <summary>A provider error with a classified reason and the native error code when available.</summary>
public sealed class FileSystemException : IOException
{
    public FileSystemException(FileSystemError error, string message, int nativeError = 0, Exception? inner = null)
        : base(message, inner)
    {
        Error = error;
        NativeError = nativeError;
    }

    public FileSystemError Error { get; }

    /// <summary>errno on POSIX backends, 0 when not applicable.</summary>
    public int NativeError { get; }
}
