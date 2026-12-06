namespace Furrowbox.Api.Tests;

/// <summary>A clock the tests move by hand.</summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;

    public void AdvanceDays(int days) => Advance(TimeSpan.FromDays(days));

    public void Set(DateTimeOffset now) => _now = now;
}
