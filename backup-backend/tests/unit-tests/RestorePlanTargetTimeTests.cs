using BackupPlatform.Application.Restores;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests;

public sealed class RestorePlanTargetTimeTests
{
    private static readonly DateTimeOffset Chosen = new(2026, 12, 20, 9, 30, 0, TimeSpan.FromHours(3));

    [Fact]
    public void A_chosen_time_with_whole_seconds_is_accepted() => new RestorePlanPrecheckRequest(At: Chosen).Validate();

    [Theory]
    [InlineData(1)]
    [InlineData(5_000_000)]
    public void A_chosen_time_with_a_fraction_of_a_second_is_refused_and_never_cut(long ticks) =>
        Assert.Throws<InvalidRestoreRequestException>(() => new RestorePlanPrecheckRequest(At: Chosen.AddTicks(ticks)).Validate());
}
