using Furrowbox.Api.Errors;
using Furrowbox.Api.Models;
using Furrowbox.Api.Services;

namespace Furrowbox.Api.Tests;

public sealed class ShareFarmTests
{
    /// <summary>The week under test: Barn pickup Tue 17 Nov, Library pickup Thu 19 Nov.</summary>
    private static readonly DateOnly Week = new(2026, 11, 16);

    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.Zero));
    private readonly ShareFarm _farm;

    public ShareFarmTests()
    {
        _farm = new ShareFarm(_clock);
    }

    private Member Join(string name, ShareSize share = ShareSize.Small, string site = "BARN", params string[] dislikes) =>
        _farm.CreateMember(new CreateMemberRequest(name, share, site, dislikes));

    private void Harvest(DateOnly week, string crop, decimal quantity, decimal portion = 1, string unit = "bunch") =>
        _farm.AddHarvest(week, new AddHarvestRequest(crop, unit, quantity, portion));

    private void SetNow(int month, int day, int hour = 10) =>
        _clock.Set(new DateTimeOffset(2026, month, day, hour, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Members_AreNormalizedAndValidated()
    {
        var ada = Join("  Ada Moreno ", ShareSize.Full, "barn", " Kale ", "kale", "");
        Assert.Equal("Ada Moreno", ada.Name);
        Assert.Equal("BARN", ada.SiteCode);
        Assert.Equal(["kale"], ada.Dislikes);
        Assert.Equal(4, ada.HoldsLeft);

        Assert.Throws<ConflictException>(() => Join("ada moreno"));
        var badSite = Assert.Throws<ValidationException>(() => Join("Ben", site: "PIER"));
        Assert.Equal("siteCode must be one of: BARN, LIBRARY", badSite.Message);
    }

    [Fact]
    public void Holds_CloseTwoDaysBeforeEachSitesPickup()
    {
        var barn = Join("Ben", site: "BARN");
        var library = Join("Chloe", site: "LIBRARY");

        SetNow(11, 14, 23); // Saturday night: both still open
        Assert.Equal([Week], _farm.AddHold(barn.Id, Week).Holds);

        SetNow(11, 15, 1); // Sunday: Tuesday's barn pickup has closed, Thursday's library pickup hasn't
        var closed = Assert.Throws<ConflictException>(() => _farm.RemoveHold(barn.Id, Week));
        Assert.Equal("Holds for Ben's Tue 17 Nov pickup closed at 2026-11-15 00:00 UTC", closed.Message);
        Assert.Equal(3, _farm.AddHold(library.Id, Week).HoldsLeft);

        SetNow(11, 17, 0);
        Assert.Throws<ConflictException>(() => _farm.RemoveHold(library.Id, Week));
    }

    [Fact]
    public void Holds_AreLimitedAndMustStartOnMonday()
    {
        var ben = Join("Ben");
        for (var i = 0; i < FarmPolicy.MaxHoldsPerSeason; i++)
        {
            _farm.AddHold(ben.Id, Week.AddDays(7 * i));
        }
        Assert.Throws<ConflictException>(() => _farm.AddHold(ben.Id, Week));
        var full = Assert.Throws<ConflictException>(() => _farm.AddHold(ben.Id, Week.AddDays(28)));
        Assert.Equal("Ben has used all 4 holds this season", full.Message);

        var notMonday = Assert.Throws<ValidationException>(() => _farm.AddHold(ben.Id, new DateOnly(2026, 11, 18)));
        Assert.Equal("Weeks start on Monday; 2026-11-18 is a Wednesday (try 2026-11-16)", notMonday.Message);
        Assert.Throws<NotFoundException>(() => _farm.RemoveHold(ben.Id, Week.AddDays(35)));

        var paused = _farm.UpdateMember(Join("Dev").Id, new UpdateMemberRequest(null, null, null, null, false));
        Assert.Throws<ConflictException>(() => _farm.AddHold(paused.Id, Week));
    }

    [Fact]
    public void Harvest_IsValidatedAndUnique()
    {
        Harvest(Week, "Kale", 8);
        Assert.Throws<ConflictException>(() => Harvest(Week, "kale", 4));
        Assert.Throws<ValidationException>(() => Harvest(Week, "Leeks", 0));
        Assert.Throws<ValidationException>(() => Harvest(Week, "Leeks", 2, portion: 3));
        Assert.Throws<ValidationException>(() => Harvest(Week, " ", 2));

        var week = _farm.GetWeek(Week);
        Assert.Equal(WeekStatus.Open, week.Status);
        _farm.RemoveHarvest(Week, week.Harvest.Single().Id);
        Assert.Empty(_farm.GetWeek(Week).Harvest);
    }

    [Fact]
    public void Pack_SkipsHeldAndPausedMembers_RemembersShortages_AndLocksTheWeek()
    {
        Join("Ada", ShareSize.Full);
        var ben = Join("Ben");
        var chloe = Join("Chloe", ShareSize.Full, "LIBRARY");
        var dev = Join("Dev");
        _farm.AddHold(dev.Id, Week);
        var paused = Join("Elif");
        _farm.UpdateMember(paused.Id, new UpdateMemberRequest(null, null, null, null, false));
        Harvest(Week, "Beets", 4);
        Harvest(Week, "Potatoes", 20, 2, "lb");

        var preview = _farm.Preview(Week);
        Assert.Equal(WeekStatus.Open, preview.Status);
        Assert.Equal(WeekStatus.Open, _farm.GetWeek(Week).Status);
        Assert.Equal(["Dev"], preview.OnHold);

        var plan = _farm.Pack(Week);
        Assert.Equal(3, plan.Boxes);
        Assert.Equal(5, plan.Shares);
        // Beets: Ada 2, Ben 1, then 1 left for Chloe's 2 → Chloe is short.
        var chloeBox = plan.BoxList.Single(b => b.MemberName == "Chloe");
        Assert.Equal(["Beets"], chloeBox.Shortages);
        Assert.Equal(new DateOnly(2026, 11, 19), chloeBox.PickupOn);
        Assert.Equal([new LeftoverItem("Beets", "bunch", 1), new LeftoverItem("Potatoes", "lb", 10)], plan.MarketTable);
        Assert.Equal(1, _farm.GetMember(chloe.Id).TimesShorted);
        Assert.Equal(0, _farm.GetMember(ben.Id).TimesShorted);

        Assert.Throws<ConflictException>(() => _farm.Pack(Week));
        Assert.Throws<ConflictException>(() => Harvest(Week, "Leeks", 5));
        var locked = Assert.Throws<ConflictException>(() => _farm.RemoveHold(dev.Id, Week));
        Assert.Equal("The week of 2026-11-16 is already packed", locked.Message);

        // Next week Chloe goes first when beets run short again.
        var next = Week.AddDays(7);
        Harvest(next, "Beets", 2);
        var nextPlan = _farm.Pack(next);
        Assert.Equal([new BoxItem("Beets", "bunch", 2, null)], nextPlan.BoxList.Single(b => b.MemberName == "Chloe").Items);
    }

    [Fact]
    public void Pack_NeedsAHarvestAndSomeoneToPackFor()
    {
        Assert.Throws<ConflictException>(() => _farm.Preview(Week));
        Harvest(Week, "Kale", 4);
        var empty = Assert.Throws<ConflictException>(() => _farm.Pack(Week));
        Assert.Equal("No active members are receiving a box the week of 2026-11-16", empty.Message);
    }

    [Fact]
    public void Pickup_HappensOnPickupDayOnly_ThenBoxesAreDonated()
    {
        Join("Ada", ShareSize.Full, "BARN");
        Join("Chloe", ShareSize.Full, "LIBRARY");
        Harvest(Week, "Kale", 10);
        var boxes = _farm.Pack(Week).BoxList;
        var ada = boxes.Single(b => b.MemberName == "Ada");
        var chloe = boxes.Single(b => b.MemberName == "Chloe");

        SetNow(11, 16);
        var early = Assert.Throws<ConflictException>(() => _farm.PickUp(ada.Id));
        Assert.Equal("Ada's box is ready for pickup on Tue 17 Nov", early.Message);

        SetNow(11, 17, 17);
        Assert.Equal(BoxStatus.PickedUp, _farm.PickUp(ada.Id).Status);
        Assert.Throws<ConflictException>(() => _farm.PickUp(ada.Id));

        SetNow(11, 20, 9);
        Assert.Equal(BoxStatus.Donated, _farm.GetBox(chloe.Id).Status);
        var late = Assert.Throws<ConflictException>(() => _farm.PickUp(chloe.Id));
        Assert.Equal("Pickup closed on Thu 19 Nov; Chloe's box went to the food pantry", late.Message);

        var counts = _farm.GetWeek(Week).BoxesByStatus;
        Assert.Equal(1, counts["PickedUp"]);
        Assert.Equal(1, counts["Donated"]);
        Assert.Single(_farm.ListBoxes(Week, "library", BoxStatus.Donated).Items);
    }

    [Theory]
    [InlineData(2026, 12, 6)]  // Sunday
    [InlineData(2026, 12, 7)]  // Monday
    [InlineData(2026, 12, 10)] // Thursday
    public void SeedDemo_WorksOnAnyDay(int year, int month, int day)
    {
        _clock.Set(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero));
        _farm.SeedDemo();

        var today = new DateOnly(year, month, day);
        var lastWeek = FarmPolicy.WeekOf(today.AddDays(-4));
        var nextWeek = FarmPolicy.WeekOf(today).AddDays(7);

        var last = _farm.GetWeek(lastWeek);
        Assert.Equal(WeekStatus.Packed, last.Status);
        Assert.Equal(5, last.BoxesByStatus["PickedUp"]);
        Assert.Equal(1, last.BoxesByStatus["Donated"]);
        Assert.Equal(1, _farm.ListMembers(null, null, "farah").Items.Single().TimesShorted);

        var next = _farm.GetWeek(nextWeek);
        Assert.Equal(WeekStatus.Open, next.Status);
        Assert.Equal(["Elif Kaya"], next.OnHold);
        var preview = _farm.Preview(nextWeek);
        Assert.Equal(["Salad mix"], preview.BoxList.Single(b => b.MemberName == "Chloe Tran").Shortages);
        Assert.Contains(preview.BoxList.Single(b => b.MemberName == "Ben Okafor").Items,
            i => i.Note == "swap for Kale");
    }
}
