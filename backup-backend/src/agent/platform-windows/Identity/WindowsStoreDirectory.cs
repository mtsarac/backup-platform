using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using BackupPlatform.Agent.Core.Identity;

namespace BackupPlatform.Agent.Platform.Windows.Identity;

[SupportedOSPlatform("windows")]
internal sealed class WindowsStoreDirectory
{
    internal const string IdentityFileName = "agent-identity.bin";

    internal const string TemporaryPrefix = "." + IdentityFileName + ".";
    internal const string TemporarySuffix = ".tmp";

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public WindowsStoreDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The store directory must be an absolute path.", nameof(path));
        }

        Location = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    }

    public string Location { get; }

    public string FilePath => System.IO.Path.Combine(Location, IdentityFileName);

    public bool Prepare(bool create)
    {
        VerifyPathHasNoReparsePoints();
        var directory = new DirectoryInfo(Location);
        if (!directory.Exists)
        {
            if (!create)
            {
                return false;
            }

            Create(directory);
            VerifyPathHasNoReparsePoints();
            directory.Refresh();
        }

        VerifyDirectorySecurity(directory);
        return true;
    }

    public void VerifyIdentityFile(string path)
    {
        if (IsReparsePoint(path) is true)
        {
            throw new AgentCredentialStoreException("The agent identity location must not be a symbolic link or junction.");
        }

        try
        {
            var file = new FileInfo(path);
            if (Assess(file.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), CurrentUser()) != StoreAclProblem.None)
            {
                throw new AgentCredentialStoreException("The agent identity file has permissions that allow other accounts access.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new AgentCredentialStoreException("The permissions of the agent identity file could not be verified.", exception);
        }
    }

    internal static bool? IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new AgentCredentialStoreException("The agent identity location could not be inspected.", exception);
        }
    }

    internal static StoreAclProblem Assess(FileSystemSecurity security, SecurityIdentifier current)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !IsTrusted(owner, current))
        {
            return StoreAclProblem.UntrustedOwner;
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && (rule.IdentityReference is not SecurityIdentifier sid || !IsTrusted(sid, current)))
            {
                return StoreAclProblem.UntrustedAccess;
            }
        }

        return StoreAclProblem.None;
    }

    internal static DirectorySecurity CreateProtectedSecurity(SecurityIdentifier current)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var principal in new[] { current, LocalSystem, Administrators }.Distinct())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                principal,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        return security;
    }

    internal static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new AgentCredentialStoreException("The account the agent runs as has no security identifier.");
    }

    private static bool IsTrusted(SecurityIdentifier sid, SecurityIdentifier current) =>
        sid == current || sid == LocalSystem || sid == Administrators;

    private void Create(DirectoryInfo directory)
    {
        try
        {
            directory.Create(CreateProtectedSecurity(CurrentUser()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new AgentCredentialStoreException("The agent identity directory could not be created.", exception);
        }
    }

    private void VerifyPathHasNoReparsePoints()
    {
        var root = System.IO.Path.GetPathRoot(Location) ?? string.Empty;
        var components = new Stack<string>();
        for (var current = Location; !string.IsNullOrEmpty(current) && !SamePath(current, root); current = System.IO.Path.GetDirectoryName(current))
        {
            components.Push(current);
        }

        foreach (var component in components)
        {
            if (IsReparsePoint(component) is true)
            {
                throw new AgentCredentialStoreException(
                    "The agent identity location must not be, or be reached through, a symbolic link, junction or mount point.");
            }
        }
    }

    private void VerifyDirectorySecurity(DirectoryInfo directory)
    {
        var current = CurrentUser();
        try
        {
            var problem = Assess(directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), current);
            if (problem == StoreAclProblem.None)
            {
                return;
            }

            if (problem == StoreAclProblem.UntrustedOwner)
            {
                throw new AgentCredentialStoreException(
                    "The agent identity directory is owned by an account the agent does not trust and cannot be made safe.");
            }

            if (!ContainsOnlyStoreFiles(directory))
            {
                throw new AgentCredentialStoreException(
                    "The agent identity directory has permissions that allow other accounts access and holds files that are not the agent's, so it was not changed.");
            }

            directory.SetAccessControl(CreateProtectedSecurity(current));
            if (Assess(directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), current) != StoreAclProblem.None)
            {
                throw new AgentCredentialStoreException("The agent identity directory permissions could not be restricted.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new AgentCredentialStoreException("The permissions of the agent identity directory could not be verified or restricted.", exception);
        }
    }

    private static bool ContainsOnlyStoreFiles(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            var name = entry.Name;
            var isStoreFile = entry is FileInfo
                && (name == IdentityFileName || name == ".enrollment.lock" || name == "client-certificate.pfx"
                    || (name.StartsWith("client-certificate.pfx.", StringComparison.Ordinal) && Guid.TryParseExact(name["client-certificate.pfx.".Length..], "N", out _))
                    || (name.StartsWith(TemporaryPrefix, StringComparison.Ordinal) && name.EndsWith(TemporarySuffix, StringComparison.Ordinal)));
            if (!isStoreFile)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            System.IO.Path.TrimEndingDirectorySeparator(left),
            System.IO.Path.TrimEndingDirectorySeparator(right),
            StringComparison.OrdinalIgnoreCase);
}

internal enum StoreAclProblem
{
    None = 0,

    UntrustedOwner,

    UntrustedAccess
}
