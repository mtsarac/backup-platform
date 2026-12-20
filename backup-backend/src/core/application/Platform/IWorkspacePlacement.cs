namespace BackupPlatform.Application.Platform;

public enum WorkspacePlacementOutcome
{
    Placed,
    NoArea,
    AreaDisabled
}

public sealed record WorkspacePlacementResult(WorkspacePlacementOutcome Outcome, Guid AreaId = default);

public interface IWorkspacePlacement
{
    Task<WorkspacePlacementResult> PlaceAsync(CancellationToken cancellationToken);
}
