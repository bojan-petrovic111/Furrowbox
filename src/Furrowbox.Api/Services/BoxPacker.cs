using Furrowbox.Api.Models;

namespace Furrowbox.Api.Services;

/// <summary>A member's view of one week's packing: share size, dislikes, and short history.</summary>
public sealed record Recipient(
    Guid MemberId,
    string Name,
    ShareSize Share,
    IReadOnlySet<string> Dislikes,
    int TimesShorted);

public sealed record PackedBox(Recipient Recipient, IReadOnlyList<BoxItem> Items, IReadOnlyList<string> Shortages);

public sealed record PackOutcome(IReadOnlyList<PackedBox> Boxes, IReadOnlyList<LeftoverItem> Leftovers);

/// <summary>
/// Splits a week's harvest into boxes. Pure and deterministic, so it is easy to test.
/// <list type="number">
/// <item>Each crop goes to everyone who doesn't dislike it, one portion per share unit.</item>
/// <item>When a crop runs short, members shorted in earlier weeks are served first, then by name.</item>
/// <item>Members who dislike a crop get a swap from the crop with the most portions left.</item>
/// <item>Whatever is left goes to the market table.</item>
/// </list>
/// </summary>
public static class BoxPacker
{
    public static PackOutcome Pack(IReadOnlyList<Recipient> recipients, IReadOnlyList<HarvestItem> harvest)
    {
        var remaining = harvest.ToDictionary(h => h.Crop, h => h.Quantity, StringComparer.OrdinalIgnoreCase);
        var items = recipients.ToDictionary(r => r.MemberId, _ => new List<BoxItem>());
        var shortages = recipients.ToDictionary(r => r.MemberId, _ => new List<string>());

        foreach (var crop in harvest)
        {
            var queue = recipients
                .Where(r => !Dislikes(r, crop.Crop))
                .OrderByDescending(r => r.TimesShorted)
                .ThenByDescending(r => shortages[r.MemberId].Count)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var recipient in queue)
            {
                var portion = FarmPolicy.Portion(crop, recipient.Share);
                if (remaining[crop.Crop] >= portion)
                {
                    items[recipient.MemberId].Add(new BoxItem(crop.Crop, crop.Unit, portion, null));
                    remaining[crop.Crop] -= portion;
                }
                else
                {
                    shortages[recipient.MemberId].Add(crop.Crop);
                }
            }
        }

        foreach (var recipient in recipients.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var disliked in harvest.Where(h => Dislikes(recipient, h.Crop)))
            {
                var swap = harvest
                    .Where(h => !Dislikes(recipient, h.Crop))
                    .Select(h => (Crop: h, Portion: FarmPolicy.Portion(h, recipient.Share)))
                    .Where(c => remaining[c.Crop.Crop] >= c.Portion)
                    .OrderByDescending(c => remaining[c.Crop.Crop] / c.Portion)
                    .Select(c => c.Crop)
                    .FirstOrDefault();

                if (swap is null)
                {
                    shortages[recipient.MemberId].Add($"{disliked.Crop} (no swap left)");
                    continue;
                }

                var portion = FarmPolicy.Portion(swap, recipient.Share);
                items[recipient.MemberId].Add(new BoxItem(swap.Crop, swap.Unit, portion, $"swap for {disliked.Crop}"));
                remaining[swap.Crop] -= portion;
            }
        }

        var boxes = recipients
            .Select(r => new PackedBox(r, items[r.MemberId], shortages[r.MemberId]))
            .ToList();
        var leftovers = harvest
            .Where(h => remaining[h.Crop] > 0)
            .Select(h => new LeftoverItem(h.Crop, h.Unit, remaining[h.Crop]))
            .ToList();
        return new PackOutcome(boxes, leftovers);
    }

    private static bool Dislikes(Recipient recipient, string crop) => recipient.Dislikes.Contains(crop);
}
