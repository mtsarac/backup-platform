namespace BackupPlatform.Agent.Core.Identity;

public sealed record AgentLocalIdentity
{
    public AgentLocalIdentity(Guid agentId, Uri serverUri, Guid installationId, AgentStoredCredential current, AgentStoredCredential? pending = null)
    {
        if (agentId == Guid.Empty)
        {
            throw new ArgumentException("An agent identifier must not be empty.", nameof(agentId));
        }
        ArgumentNullException.ThrowIfNull(serverUri);
        if (!serverUri.IsAbsoluteUri || serverUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The backend address must be an absolute HTTPS URI.", nameof(serverUri));
        }
        if (installationId == Guid.Empty)
        {
            throw new ArgumentException("An installation identifier must not be empty.", nameof(installationId));
        }
        ArgumentNullException.ThrowIfNull(current);
        if (pending is not null && pending.Generation != current.Generation + 1)
        {
            throw new ArgumentException("A pending credential must be the generation after the current credential.", nameof(pending));
        }
        AgentId = agentId;
        ServerUri = serverUri;
        InstallationId = installationId;
        Current = current;
        Pending = pending;
    }

    public Guid AgentId { get; }
    public Uri ServerUri { get; }
    public Guid InstallationId { get; }
    public AgentStoredCredential Current { get; }
    public AgentStoredCredential? Pending { get; }

    public AgentLocalIdentity WithPending(AgentStoredCredential pending) => new(AgentId, ServerUri, InstallationId, Current, pending);

    public AgentLocalIdentity WithPendingPromoted() =>
        new(AgentId, ServerUri, InstallationId, Pending ?? throw new InvalidOperationException("There is no pending credential to promote."));

    public AgentLocalIdentity WithoutPending() => new(AgentId, ServerUri, InstallationId, Current);
}
