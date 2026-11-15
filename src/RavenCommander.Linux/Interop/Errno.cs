using System.Runtime.InteropServices;
using RavenCommander.Core.Providers;

namespace RavenCommander.Linux.Interop;

internal static class Errno
{
    public const int EPERM = 1, ENOENT = 2, EIO = 5, EACCES = 13, EBUSY = 16, EEXIST = 17, EXDEV = 18,
        ENOTDIR = 20, ENOTTY = 25, EISDIR = 21, EINVAL = 22, ENOSPC = 28, EROFS = 30, EMLINK = 31, ENAMETOOLONG = 36,
        ENOSYS = 38, ERANGE = 34, ENODATA = 61, ENOTEMPTY = 39, ELOOP = 40, EOPNOTSUPP = 95, EDQUOT = 122;

    public static FileSystemError Classify(int errno) => errno switch
    {
        ENOENT => FileSystemError.NotFound,
        EACCES or EPERM => FileSystemError.AccessDenied,
        EEXIST => FileSystemError.AlreadyExists,
        ENOTDIR => FileSystemError.NotADirectory,
        EISDIR => FileSystemError.IsADirectory,
        ENOTEMPTY => FileSystemError.DirectoryNotEmpty,
        ENOSPC or EDQUOT => FileSystemError.NoSpace,
        EROFS => FileSystemError.ReadOnly,
        EXDEV => FileSystemError.CrossDevice,
        ELOOP or EMLINK => FileSystemError.TooManyLinks,
        ENAMETOOLONG => FileSystemError.NameTooLong,
        EOPNOTSUPP or ENOSYS or ENOTTY => FileSystemError.NotSupported,
        EBUSY => FileSystemError.Busy,
        EINVAL => FileSystemError.InvalidArgument,
        EIO => FileSystemError.Io,
        _ => FileSystemError.Unknown,
    };

    public static FileSystemException Exception(int errno, string operation, string displayPath) =>
        new(Classify(errno), $"{operation} '{displayPath}': {Marshal.GetPInvokeErrorMessage(errno)}", errno);

    public static FileSystemException Last(string operation, string displayPath) =>
        Exception(Marshal.GetLastPInvokeError(), operation, displayPath);
}
