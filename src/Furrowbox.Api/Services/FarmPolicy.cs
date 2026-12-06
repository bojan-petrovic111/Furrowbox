using Furrowbox.Api.Models;

namespace Furrowbox.Api.Services;

/// <summary>Share rules for the season.</summary>
public static class FarmPolicy
{
    /// <summary>Holds close at midnight two days before the member's pickup day.</summary>
    public const int HoldCutoffDays = 2;

    /// <summary>Each member may skip up to four weeks a season.</summary>
    public const int MaxHoldsPerSeason = 4;

    public static int Units(ShareSize share) => share == ShareSize.Full ? 2 : 1;

    public static decimal Portion(HarvestItem crop, ShareSize share) => crop.SmallPortion * Units(share);

    public static bool IsWeekStart(DateOnly day) => day.DayOfWeek == DayOfWeek.Monday;

    public static DateOnly WeekOf(DateOnly day) =>
        day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static DateOnly PickupOn(DateOnly week, Site site) =>
        week.AddDays(((int)site.PickupDay + 6) % 7);

    /// <summary>The last moment a hold can be placed or removed for that pickup.</summary>
    public static DateTimeOffset HoldCutoff(DateOnly pickupOn) =>
        new(pickupOn.AddDays(-HoldCutoffDays).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
