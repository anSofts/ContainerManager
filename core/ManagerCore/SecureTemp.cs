using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ContainerManager.Core;

/// <summary>
/// Temporary directories readable only by the current user. On Unix they are 0700 and
/// files written with <see cref="WriteFile"/> are 0600, as in the macOS app. On Windows the
/// inheritance from %TEMP% is cut and the single ACL entry is the current user's, which
/// the files created inside inherit.
/// </summary>
public static class SecureTemp
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static string CreateDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(path)) throw new Failure("Cartella temporanea già esistente.");
        if (OperatingSystem.IsWindows()) CreateWindows(path);
        else Directory.CreateDirectory(path, OwnerOnly);
        return path;
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindows(string path)
    {
        var user = WindowsIdentity.GetCurrent().User ?? throw new Failure("Utente corrente non identificabile.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.CreateDirectory(path);
    }

    /// <summary>Writes a new file that only the current user can read (0600 on Unix).</summary>
    public static async Task WriteFileAsync(string path, string content, CancellationToken cancellation)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerFile;
        await using var stream = new FileStream(path, options);
        await stream.WriteAsync(new UTF8Encoding(false).GetBytes(content), cancellation);
    }

    /// <summary>True when only the current user can access the file or directory.</summary>
    public static bool IsPrivate(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                                        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & others) == 0;
        }
        return IsPrivateWindows(path);
    }

    [SupportedOSPlatform("windows")]
    private static bool IsPrivateWindows(string path)
    {
        var user = WindowsIdentity.GetCurrent().User;
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl()
            : new FileInfo(path).GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        return rules.Count > 0 && rules.All(rule => rule.IdentityReference.Equals(user));
    }

    public static void Remove(string? path)
    {
        if (path is null) return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
