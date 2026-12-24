using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Agents;

public sealed class Agent : ITenantOwned
{
    public const int MaximumHostNameLength = 255;

    public Agent(AgentId id, TenantId tenantId, AgentSoftware software, string? hostName = null, Guid? installationId = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(software);
        if (hostName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
            hostName = hostName.Trim();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(hostName.Length, MaximumHostNameLength);
        }
        if (installationId == Guid.Empty)
        {
            throw new ArgumentException("An installation identity must not be empty.", nameof(installationId));
        }
        Id = id;
        TenantId = tenantId;
        Software = software;
        HostName = hostName;
        InstallationId = installationId;
    }

    public AgentId Id { get; }
    public TenantId TenantId { get; }
    public string? HostName { get; }
    public Guid? InstallationId { get; }
    public AgentSoftware Software { get; private set; }
    public AgentStatus Status { get; private set; } = AgentStatus.PendingEnrollment;
    public CapabilitySet Capabilities { get; private set; } = CapabilitySet.Empty;
    public int CredentialGeneration { get; private set; }
    public bool CertificateBound { get; private set; }
    public DateTimeOffset? CertificateExpiresAt { get; private set; }
    public DateTimeOffset? CertificateRecordedAt { get; private set; }
    public DateTimeOffset? PendingCertificateExpiresAt { get; private set; }
    public DateTimeOffset? PendingCertificateRecordedAt { get; private set; }
    public Guid? PendingCertificateCredentialId { get; private set; }

    public void RecordEnrollment()
    {
        RequireStatus(AgentStatus.PendingEnrollment);
        CredentialGeneration = 1;
        Status = AgentStatus.Active;
    }

    public void BindCertificate()
    {
        EnsureEnrolled();
        CertificateBound = true;
    }

    public void RecordCertificate(DateTimeOffset expiresAt, DateTimeOffset recordedAt)
    {
        EnsureEnrolled();
        CertificateExpiresAt = expiresAt.ToUniversalTime();
        CertificateRecordedAt = recordedAt.ToUniversalTime();
    }

    public void RecordPendingCertificate(DateTimeOffset expiresAt, DateTimeOffset recordedAt, Guid credentialId)
    {
        EnsureEnrolled();
        if (credentialId == Guid.Empty) throw new ArgumentException("A credential identifier must not be empty.", nameof(credentialId));
        PendingCertificateExpiresAt = expiresAt.ToUniversalTime();
        PendingCertificateRecordedAt = recordedAt.ToUniversalTime();
        PendingCertificateCredentialId = credentialId;
    }

    public void ClearPendingCertificate()
    {
        PendingCertificateExpiresAt = null;
        PendingCertificateRecordedAt = null;
        PendingCertificateCredentialId = null;
    }

    public void PromotePendingCertificate(Guid credentialId)
    {
        if (PendingCertificateCredentialId != credentialId) return;
        BindCertificate();
        CertificateExpiresAt = PendingCertificateExpiresAt;
        CertificateRecordedAt = PendingCertificateRecordedAt;
        ClearPendingCertificate();
    }

    public void Disable()
    {
        RequireStatus(AgentStatus.Active);
        Status = AgentStatus.Disabled;
    }

    public void Enable()
    {
        RequireStatus(AgentStatus.Disabled);
        Status = AgentStatus.Active;
    }

    public void Revoke()
    {
        EnsureNotRevoked();
        Status = AgentStatus.Revoked;
    }

    public void RecordCredentialRotation()
    {
        EnsureEnrolled();
        CredentialGeneration = checked(CredentialGeneration + 1);
    }

    public void UpdateSoftware(AgentSoftware software)
    {
        ArgumentNullException.ThrowIfNull(software);
        EnsureEnrolled();
        if (software.Platform != Software.Platform)
        {
            throw new InvalidOperationException("An agent cannot change its operating system identity.");
        }
        Software = software;
    }

    public void ReplaceCapabilities(CapabilitySet capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        EnsureEnrolled();
        Capabilities = capabilities;
    }

    private void EnsureEnrolled()
    {
        if (Status is not (AgentStatus.Active or AgentStatus.Disabled))
        {
            throw new InvalidOperationException("The agent must be enrolled and not revoked.");
        }
    }

    private void EnsureNotRevoked()
    {
        if (Status == AgentStatus.Revoked)
        {
            throw new InvalidOperationException("Revocation is terminal for this agent identity.");
        }
    }

    private void RequireStatus(AgentStatus status)
    {
        if (Status != status)
        {
            throw new InvalidOperationException($"This operation requires status {status}.");
        }
    }
}
