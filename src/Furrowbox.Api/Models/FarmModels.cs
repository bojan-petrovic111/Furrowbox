namespace Furrowbox.Api.Models;

/// <summary>A small share counts as one portion of each crop; a full share as two.</summary>
public enum ShareSize
{
    Small,
    Full
}

public enum WeekStatus
{
    Open,
    Packed
}

/// <summary>Packed boxes wait for pickup day; unclaimed boxes are donated when the day ends.</summary>
public enum BoxStatus
{
    Packed,
    PickedUp,
    Donated
}

public sealed record Site(string Code, string Name, DayOfWeek PickupDay);

public sealed record Member(
    Guid Id,
    string Name,
    ShareSize Share,
    string SiteCode,
    IReadOnlyList<string> Dislikes,
    IReadOnlyList<DateOnly> Holds,
    int HoldsLeft,
    int TimesShorted,
    bool Active,
    DateTimeOffset CreatedAt);

public sealed record HarvestItem(
    Guid Id,
    string Crop,
    string Unit,
    decimal Quantity,
    decimal SmallPortion);

public sealed record BoxItem(string Crop, string Unit, decimal Quantity, string? Note);

public sealed record Box(
    Guid Id,
    DateOnly Week,
    Guid MemberId,
    string MemberName,
    ShareSize Share,
    string SiteCode,
    DateOnly PickupOn,
    BoxStatus Status,
    DateTimeOffset? PickedUpAt,
    IReadOnlyList<BoxItem> Items,
    IReadOnlyList<string> Shortages);

public sealed record LeftoverItem(string Crop, string Unit, decimal Quantity);

/// <summary>The result of packing (or previewing) a week.</summary>
public sealed record PackPlan(
    DateOnly Week,
    WeekStatus Status,
    int Boxes,
    int Shares,
    IReadOnlyList<string> OnHold,
    IReadOnlyList<Box> BoxList,
    IReadOnlyList<LeftoverItem> MarketTable);

public sealed record WeekView(
    DateOnly Week,
    WeekStatus Status,
    IReadOnlyList<HarvestItem> Harvest,
    int MembersReceiving,
    int SharesReceiving,
    IReadOnlyList<string> OnHold,
    IReadOnlyList<LeftoverItem> MarketTable,
    IReadOnlyDictionary<string, int> BoxesByStatus);

public sealed record CreateMemberRequest(
    string Name,
    ShareSize Share,
    string SiteCode,
    IReadOnlyList<string>? Dislikes);

public sealed record UpdateMemberRequest(
    string? Name,
    ShareSize? Share,
    string? SiteCode,
    IReadOnlyList<string>? Dislikes,
    bool? Active);

public sealed record HoldRequest(DateOnly Week);

public sealed record AddHarvestRequest(
    string Crop,
    string Unit,
    decimal Quantity,
    decimal SmallPortion);

public sealed record MemberListResponse(IReadOnlyList<Member> Items, int Total);

public sealed record BoxListResponse(IReadOnlyList<Box> Items, int Total);
