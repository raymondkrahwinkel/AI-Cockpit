using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Cockpit.Infrastructure.Configuration;

[SupportedOSPlatform("windows")]
internal static class WindowsPrivateAccess
{
    public static void Restrict(string path, bool directory, bool create = false)
    {
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier owner = identity.User ?? throw new UnauthorizedAccessException("No Windows owner identity.");
        InheritanceFlags inheritance = directory ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        FileSystemSecurity security = directory ? new DirectorySecurity() : new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        if (create && !Directory.Exists(path))
        {
            security.SetOwner(owner);
            new DirectoryInfo(path).Create((DirectorySecurity)security);
        }

        // AC-2401: writing a directory ACL re-propagates it over the whole tree (seconds on the state root), so only a wrong one is written.
        FileSystemSecurity actual = _Read(path, directory);
        if (_IsPrivate(actual, owner, inheritance))
        {
            return;
        }

        if (!owner.Equals(actual.GetOwner(typeof(SecurityIdentifier))))
        {
            security.SetOwner(owner);
        }

        if (directory)
        {
            new DirectoryInfo(path).SetAccessControl((DirectorySecurity)security);
        }
        else
        {
            new FileInfo(path).SetAccessControl((FileSecurity)security);
        }

        if (!_IsPrivate(_Read(path, directory), owner, inheritance))
        {
            throw new UnauthorizedAccessException("Private storage ACL verification failed.");
        }
    }

    private static FileSystemSecurity _Read(string path, bool directory) => directory
        ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
        : new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

    private static bool _IsPrivate(FileSystemSecurity security, SecurityIdentifier owner, InheritanceFlags inheritance)
    {
        AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        return security.AreAccessRulesProtected && owner.Equals(security.GetOwner(typeof(SecurityIdentifier))) && rules.Count == 1
            && rules[0] is FileSystemAccessRule { IsInherited: false, AccessControlType: AccessControlType.Allow, FileSystemRights: FileSystemRights.FullControl } rule
            && owner.Equals(rule.IdentityReference) && rule.InheritanceFlags == inheritance && rule.PropagationFlags == PropagationFlags.None;
    }
}
