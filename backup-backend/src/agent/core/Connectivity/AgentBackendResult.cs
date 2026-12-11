using System.Diagnostics.CodeAnalysis;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Connectivity;

public enum AgentBackendFailureKind
{
    Unauthorized,
    ProtocolIncompatible,
    RateLimited,
    Transient,
    Rejected,
}

public sealed record AgentBackendFailure(AgentBackendFailureKind Kind, string Description)
{
    public TimeSpan? RetryAfter { get; init; }

    public AgentApiError? Error { get; init; }

    public int? StatusCode { get; init; }
}

public sealed class AgentBackendResult<T>
{
    private readonly T? _value;
    private readonly AgentBackendFailure? _failure;

    private AgentBackendResult(T? value, AgentBackendFailure? failure)
    {
        _value = value;
        _failure = failure;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Failure))]
    public bool IsSuccess => _failure is null;

    public T? Value => _value;

    public AgentBackendFailure? Failure => _failure;

    public static AgentBackendResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new AgentBackendResult<T>(value, null);
    }

    public static AgentBackendResult<T> NoContent() => new(default, null);

    public static AgentBackendResult<T> Fail(AgentBackendFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new AgentBackendResult<T>(default, failure);
    }
}
