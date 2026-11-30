using System.Security.AccessControl;
using System.Security.Principal;

namespace ContainerManager.Core;

/// <summary>
/// Temporary directories readable only by the current user: the Windows counterpart of
/// the 0700 directories of the macOS app. Inheritance from %TEMP% is cut, so files
/// created inside (such as env files with secrets) get the same single ACL entry.
/// </summary>
public static class SecureTemp
{
    public static string CreateDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        var user = WindowsIdentity.GetCurrent().User ?? throw new Failure("Utente corrente non identificabile.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(path)) throw new Failure("Cartella temporanea già esistente.");
        security.CreateDirectory(path);
        return path;
    }

    /// <summary>True when every access rule on the file or directory belongs to the current user.</summary>
    public static bool IsPrivate(string path)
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
