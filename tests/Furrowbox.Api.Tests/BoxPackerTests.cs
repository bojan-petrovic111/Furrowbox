using Furrowbox.Api.Models;
using Furrowbox.Api.Services;

namespace Furrowbox.Api.Tests;

public sealed class BoxPackerTests
{
    private static Recipient Person(string name, ShareSize share, int shorted = 0, params string[] dislikes) =>
        new(Guid.NewGuid(), name, share, new HashSet<string>(dislikes, StringComparer.OrdinalIgnoreCase), shorted);

    private static HarvestItem Crop(string crop, string unit, decimal quantity, decimal portion) =>
        new(Guid.NewGuid(), crop, unit, quantity, portion);

    private static PackedBox BoxOf(PackOutcome outcome, string name) =>
        outcome.Boxes.Single(b => b.Recipient.Name == name);

    [Fact]
    public void Plenty_GivesEveryonePortionsBySizeAndLeavesTheRestForMarket()
    {
        var outcome = BoxPacker.Pack(
            [Person("Ada", ShareSize.Full), Person("Ben", ShareSize.Small)],
            [Crop("Carrots", "lb", 10, 1.5m)]);

        Assert.Equal(3m, BoxOf(outcome, "Ada").Items.Single().Quantity);
        Assert.Equal(1.5m, BoxOf(outcome, "Ben").Items.Single().Quantity);
        Assert.Equal(new LeftoverItem("Carrots", "lb", 5.5m), outcome.Leftovers.Single());
    }

    [Fact]
    public void Shortage_ServesPreviouslyShortedMembersFirstThenByName()
    {
        var outcome = BoxPacker.Pack(
            [
                Person("Ada", ShareSize.Full),
                Person("Ben", ShareSize.Small),
                Person("Chloe", ShareSize.Full),
                Person("Dev", ShareSize.Small),
                Person("Farah", ShareSize.Full, shorted: 1)
            ],
            [Crop("Salad mix", "lb", 3, 0.5m)]);

        // Farah 1.0, Ada 1.0, Ben 0.5 → 0.5 left: Chloe needs 1.0 and is skipped, Dev's 0.5 fits.
        Assert.Equal(1m, BoxOf(outcome, "Farah").Items.Single().Quantity);
        Assert.Equal(1m, BoxOf(outcome, "Ada").Items.Single().Quantity);
        Assert.Equal(0.5m, BoxOf(outcome, "Ben").Items.Single().Quantity);
        Assert.Equal(0.5m, BoxOf(outcome, "Dev").Items.Single().Quantity);
        Assert.Empty(BoxOf(outcome, "Chloe").Items);
        Assert.Equal(["Salad mix"], BoxOf(outcome, "Chloe").Shortages);
        Assert.Empty(outcome.Leftovers);
    }

    [Fact]
    public void Dislikes_AreSwappedForTheCropWithTheMostPortionsLeft()
    {
        var outcome = BoxPacker.Pack(
            [Person("Ada", ShareSize.Full), Person("Ben", ShareSize.Small, 0, "KALE")],
            [Crop("Kale", "bunch", 4, 1), Crop("Carrots", "lb", 6, 1), Crop("Leeks", "each", 10, 2)]);

        var ben = BoxOf(outcome, "Ben");
        Assert.DoesNotContain(ben.Items, i => i.Crop == "Kale");
        // After the main pass: carrots 3 left (3 portions of 1), leeks 4 left (2 portions of 2).
        var swap = Assert.Single(ben.Items, i => i.Note is not null);
        Assert.Equal(new BoxItem("Carrots", "lb", 1, "swap for Kale"), swap);
        Assert.Contains(outcome.Leftovers, l => l is { Crop: "Kale", Quantity: 2 });
    }

    [Fact]
    public void Dislikes_WithNothingLeftAreRecordedAsShortages()
    {
        var outcome = BoxPacker.Pack(
            [Person("Ada", ShareSize.Full), Person("Dev", ShareSize.Small, 0, "beets")],
            [Crop("Beets", "bunch", 5, 1), Crop("Potatoes", "lb", 2, 2)]);

        // Ada's full potato portion (4 lb) doesn't fit, Dev's small one (2 lb) does,
        // which leaves nothing that Dev could take in place of beets.
        var ada = BoxOf(outcome, "Ada");
        Assert.Equal([new BoxItem("Beets", "bunch", 2, null)], ada.Items);
        Assert.Equal(["Potatoes"], ada.Shortages);

        var dev = BoxOf(outcome, "Dev");
        Assert.Equal([new BoxItem("Potatoes", "lb", 2, null)], dev.Items);
        Assert.Equal(["Beets (no swap left)"], dev.Shortages);
        Assert.Equal([new LeftoverItem("Beets", "bunch", 3)], outcome.Leftovers);
    }
}
