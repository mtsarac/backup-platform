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
    public void A_chosen_time_with_a_fraction_of_a_second_is_refused_by_the_precheck_and_the_listing(long ticks)
    {
        var at = Chosen.AddTicks(ticks);

        var precheck = Assert.Throws<ArgumentException>(() => new RestorePlanPrecheckRequest(At: at).Validate());
        var listing = Assert.Throws<ArgumentException>(() => new RestorePointQuery(Guid.NewGuid(), Chosen.AddDays(-1), Chosen, at).Validate());

        Assert.All(new[] { precheck, listing }, refusal => Assert.Contains("whole seconds", refusal.Message, StringComparison.Ordinal));
    }
}
