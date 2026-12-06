using System.Globalization;
using Furrowbox.Api.Errors;
using Furrowbox.Api.Models;

namespace Furrowbox.Api.Services;

/// <summary>
/// In-memory members, weekly harvests, and packed boxes. One lock guards every
/// check-then-write. Time comes from <see cref="TimeProvider"/> so tests can move the clock.
/// </summary>
public sealed class ShareFarm(TimeProvider time)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Site> _sites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BARN"] = new Site("BARN", "Farm stand at the barn", DayOfWeek.Tuesday),
        ["LIBRARY"] = new Site("LIBRARY", "Eastside library porch", DayOfWeek.Thursday)
    };
    private readonly Dictionary<Guid, MemberState> _members = [];
    private readonly Dictionary<DateOnly, WeekState> _weeks = [];

    private DateTimeOffset Now => time.GetUtcNow();

    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    // ---- sites & members ------------------------------------------------------

    public IReadOnlyList<Site> ListSites() => _sites.Values.OrderBy(s => s.PickupDay).ToList();

    public Member CreateMember(CreateMemberRequest request)
    {
        var name = Required(request.Name, "name", 80);
        var site = RequireSite(request.SiteCode);
        lock (_gate)
        {
            if (_members.Values.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ConflictException($"A member named {name} already exists");
            }
            var member = new MemberState
            {
                Id = Guid.NewGuid(),
                Name = name,
                Share = request.Share,
                SiteCode = site.Code,
                Dislikes = NormalizeDislikes(request.Dislikes),
                Active = true,
                CreatedAt = Now
            };
            _members[member.Id] = member;
            return ToMember(member);
        }
    }

    public MemberListResponse ListMembers(string? site, ShareSize? share, string? q)
    {
        lock (_gate)
        {
            var items = _members.Values
                .Where(m => site is null || string.Equals(m.SiteCode, site.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(m => share is null || m.Share == share)
                .Where(m => string.IsNullOrWhiteSpace(q) || m.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(ToMember)
                .ToList();
            return new MemberListResponse(items, items.Count);
        }
    }

    public Member GetMember(Guid id)
    {
        lock (_gate)
        {
            return ToMember(RequireMember(id));
        }
    }

    public Member UpdateMember(Guid id, UpdateMemberRequest request)
    {
        lock (_gate)
        {
            var member = RequireMember(id);
            if (request.Name is not null)
            {
                member.Name = Required(request.Name, "name", 80);
            }
            if (request.Share is { } share)
            {
                member.Share = share;
            }
            if (request.SiteCode is not null)
            {
                member.SiteCode = RequireSite(request.SiteCode).Code;
            }
            if (request.Dislikes is not null)
            {
                member.Dislikes = NormalizeDislikes(request.Dislikes);
            }
            if (request.Active is { } active)
            {
                member.Active = active;
            }
            return ToMember(member);
        }
    }

    // ---- holds ----------------------------------------------------------------

    public Member AddHold(Guid memberId, DateOnly week)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var member = RequireMember(memberId);
            if (!member.Active)
            {
                throw new ConflictException($"{member.Name}'s share is paused; holds aren't needed");
            }
            CheckHoldWindow(member, week);
            if (member.Holds.Contains(week))
            {
                throw new ConflictException($"{member.Name} already has a hold for the week of {Iso(week)}");
            }
            if (member.Holds.Count >= FarmPolicy.MaxHoldsPerSeason)
            {
                throw new ConflictException(
                    $"{member.Name} has used all {FarmPolicy.MaxHoldsPerSeason} holds this season");
            }
            member.Holds.Add(week);
            return ToMember(member);
        }
    }

    public Member RemoveHold(Guid memberId, DateOnly week)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var member = RequireMember(memberId);
            if (!member.Holds.Contains(week))
            {
                throw new NotFoundException($"{member.Name} has no hold for the week of {Iso(week)}");
            }
            CheckHoldWindow(member, week);
            member.Holds.Remove(week);
            return ToMember(member);
        }
    }

    private void CheckHoldWindow(MemberState member, DateOnly week)
    {
        if (_weeks.TryGetValue(week, out var state) && state.Status == WeekStatus.Packed)
        {
            throw new ConflictException($"The week of {Iso(week)} is already packed");
        }
        var pickupOn = FarmPolicy.PickupOn(week, _sites[member.SiteCode]);
        var cutoff = FarmPolicy.HoldCutoff(pickupOn);
        if (Now >= cutoff)
        {
            throw new ConflictException(
                $"Holds for {member.Name}'s {Day(pickupOn)} pickup closed at {cutoff.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        }
    }

    // ---- weeks ----------------------------------------------------------------

    public WeekView GetWeek(DateOnly week)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var state = StateOf(week);
            var recipients = Recipients(week);
            var boxes = state.Boxes.Select(ToBox).ToList();
            var byStatus = Enum.GetValues<BoxStatus>()
                .ToDictionary(s => s.ToString(), s => boxes.Count(b => b.Status == s));
            return new WeekView(
                week,
                state.Status,
                state.Harvest.ToList(),
                state.Status == WeekStatus.Packed ? state.Boxes.Count : recipients.Count,
                state.Status == WeekStatus.Packed
                    ? state.Boxes.Sum(b => FarmPolicy.Units(b.Share))
                    : recipients.Sum(r => FarmPolicy.Units(r.Share)),
                OnHold(week),
                state.Leftovers.ToList(),
                byStatus);
        }
    }

    public HarvestItem AddHarvest(DateOnly week, AddHarvestRequest request)
    {
        RequireWeekStart(week);
        var crop = Required(request.Crop, "crop", 40);
        var unit = Required(request.Unit, "unit", 20);
        if (request.Quantity <= 0)
        {
            throw new ValidationException("quantity must be greater than zero");
        }
        if (request.SmallPortion <= 0 || request.SmallPortion > request.Quantity)
        {
            throw new ValidationException("smallPortion must be greater than zero and no more than the quantity");
        }

        lock (_gate)
        {
            var state = RequireOpen(week);
            if (state.Harvest.Any(h => string.Equals(h.Crop, crop, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ConflictException($"{crop} is already on this week's harvest list; remove it first");
            }
            var item = new HarvestItem(Guid.NewGuid(), crop, unit, request.Quantity, request.SmallPortion);
            state.Harvest.Add(item);
            return item;
        }
    }

    public void RemoveHarvest(DateOnly week, Guid itemId)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var state = RequireOpen(week);
            if (state.Harvest.RemoveAll(h => h.Id == itemId) == 0)
            {
                throw new NotFoundException($"Harvest item {itemId} not found");
            }
        }
    }

    /// <summary>Show how the boxes would be packed without locking the week.</summary>
    public PackPlan Preview(DateOnly week)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var state = RequireOpen(week);
            var (boxes, leftovers) = Plan(week, state);
            return new PackPlan(week, WeekStatus.Open, boxes.Count, boxes.Sum(b => FarmPolicy.Units(b.Share)),
                OnHold(week), boxes.Select(ToBox).ToList(), leftovers);
        }
    }

    /// <summary>Pack the week: boxes are fixed, shortages are remembered, and the harvest list locks.</summary>
    public PackPlan Pack(DateOnly week)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var state = RequireOpen(week);
            var (boxes, leftovers) = Plan(week, state);
            foreach (var box in boxes.Where(b => b.Shortages.Count > 0))
            {
                _members[box.MemberId].TimesShorted += 1;
            }
            state.Boxes.AddRange(boxes);
            state.Leftovers.AddRange(leftovers);
            state.Status = WeekStatus.Packed;
            return new PackPlan(week, WeekStatus.Packed, boxes.Count, boxes.Sum(b => FarmPolicy.Units(b.Share)),
                OnHold(week), boxes.Select(ToBox).ToList(), leftovers);
        }
    }

    // ---- boxes ----------------------------------------------------------------

    public BoxListResponse ListBoxes(DateOnly week, string? site, BoxStatus? status)
    {
        RequireWeekStart(week);
        lock (_gate)
        {
            var items = StateOf(week).Boxes
                .Select(ToBox)
                .Where(b => site is null || string.Equals(b.SiteCode, site.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(b => status is null || b.Status == status)
                .OrderBy(b => b.PickupOn)
                .ThenBy(b => b.MemberName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new BoxListResponse(items, items.Count);
        }
    }

    public Box GetBox(Guid id)
    {
        lock (_gate)
        {
            return ToBox(RequireBox(id));
        }
    }

    /// <summary>Boxes are handed out on the site's pickup day only.</summary>
    public Box PickUp(Guid id)
    {
        lock (_gate)
        {
            var box = RequireBox(id);
            if (box.PickedUpAt is not null)
            {
                throw new ConflictException($"{box.MemberName}'s box was already picked up");
            }
            if (Today < box.PickupOn)
            {
                throw new ConflictException($"{box.MemberName}'s box is ready for pickup on {Day(box.PickupOn)}");
            }
            if (Today > box.PickupOn)
            {
                throw new ConflictException(
                    $"Pickup closed on {Day(box.PickupOn)}; {box.MemberName}'s box went to the food pantry");
            }
            box.PickedUpAt = Now;
            return ToBox(box);
        }
    }

    // ---- demo -----------------------------------------------------------------

    public void Clear()
    {
        lock (_gate)
        {
            _members.Clear();
            _weeks.Clear();
        }
    }

    /// <summary>A packed week that is over (one box never collected) and next week's harvest waiting to be packed.</summary>
    public void SeedDemo()
    {
        // The latest week whose Thursday pickup is already over, and the coming week.
        var lastWeek = FarmPolicy.WeekOf(Today.AddDays(-4));
        var nextWeek = FarmPolicy.WeekOf(Today).AddDays(7);

        var ada = CreateMember(new("Ada Moreno", ShareSize.Full, "BARN", null));
        CreateMember(new("Ben Okafor", ShareSize.Small, "BARN", ["kale"]));
        CreateMember(new("Chloe Tran", ShareSize.Full, "LIBRARY", null));
        CreateMember(new("Dev Shah", ShareSize.Small, "LIBRARY", ["winter squash"]));
        var elif = CreateMember(new("Elif Kaya", ShareSize.Small, "BARN", ["beets"]));
        CreateMember(new("Farah Nadeem", ShareSize.Full, "LIBRARY", null));

        lock (_gate)
        {
            _members[elif.Id].Holds.Add(nextWeek);

            // Last week: beets ran short, so someone was shorted; one box was never collected.
            var last = StateOf(lastWeek);
            last.Harvest.AddRange([
                new HarvestItem(Guid.NewGuid(), "Beets", "bunch", 6, 1),
                new HarvestItem(Guid.NewGuid(), "Potatoes", "lb", 20, 2),
                new HarvestItem(Guid.NewGuid(), "Leeks", "each", 12, 1)
            ]);
            var (boxes, leftovers) = Plan(lastWeek, last);
            foreach (var box in boxes)
            {
                if (box.Shortages.Count > 0)
                {
                    _members[box.MemberId].TimesShorted += 1;
                }
                if (box.MemberId != ada.Id)
                {
                    box.PickedUpAt = new DateTimeOffset(box.PickupOn.ToDateTime(new TimeOnly(16, 30)), TimeSpan.Zero);
                }
            }
            last.Boxes.AddRange(boxes);
            last.Leftovers.AddRange(leftovers);
            last.Status = WeekStatus.Packed;

            var next = StateOf(nextWeek);
            next.Harvest.AddRange([
                new HarvestItem(Guid.NewGuid(), "Kale", "bunch", 8, 1),
                new HarvestItem(Guid.NewGuid(), "Carrots", "lb", 14, 1),
                new HarvestItem(Guid.NewGuid(), "Winter squash", "each", 10, 1),
                new HarvestItem(Guid.NewGuid(), "Salad mix", "lb", 3, 0.5m)
            ]);
        }
    }

    // ---- helpers --------------------------------------------------------------

    private (List<BoxState> Boxes, List<LeftoverItem> Leftovers) Plan(DateOnly week, WeekState state)
    {
        if (state.Harvest.Count == 0)
        {
            throw new ConflictException($"Nothing is on the harvest list for the week of {Iso(week)}");
        }
        var recipients = Recipients(week);
        if (recipients.Count == 0)
        {
            throw new ConflictException($"No active members are receiving a box the week of {Iso(week)}");
        }

        var outcome = BoxPacker.Pack(
            recipients.Select(m => new Recipient(m.Id, m.Name, m.Share, m.Dislikes, m.TimesShorted)).ToList(),
            state.Harvest);

        var boxes = outcome.Boxes.Select(b =>
        {
            var member = _members[b.Recipient.MemberId];
            return new BoxState
            {
                Id = Guid.NewGuid(),
                Week = week,
                MemberId = member.Id,
                MemberName = member.Name,
                Share = member.Share,
                SiteCode = member.SiteCode,
                PickupOn = FarmPolicy.PickupOn(week, _sites[member.SiteCode]),
                Items = b.Items,
                Shortages = b.Shortages
            };
        }).ToList();
        return (boxes, outcome.Leftovers.ToList());
    }

    private List<MemberState> Recipients(DateOnly week) =>
        _members.Values
            .Where(m => m.Active && !m.Holds.Contains(week))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private List<string> OnHold(DateOnly week) =>
        _members.Values
            .Where(m => m.Active && m.Holds.Contains(week))
            .Select(m => m.Name)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private WeekState StateOf(DateOnly week)
    {
        if (!_weeks.TryGetValue(week, out var state))
        {
            state = new WeekState();
            _weeks[week] = state;
        }
        return state;
    }

    private WeekState RequireOpen(DateOnly week)
    {
        var state = StateOf(week);
        if (state.Status == WeekStatus.Packed)
        {
            throw new ConflictException($"The week of {Iso(week)} is already packed");
        }
        return state;
    }

    private MemberState RequireMember(Guid id) =>
        _members.TryGetValue(id, out var member) ? member : throw new NotFoundException($"Member {id} not found");

    private BoxState RequireBox(Guid id) =>
        _weeks.Values.SelectMany(w => w.Boxes).FirstOrDefault(b => b.Id == id)
        ?? throw new NotFoundException($"Box {id} not found");

    private Site RequireSite(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || !_sites.TryGetValue(code.Trim(), out var site))
        {
            throw new ValidationException(
                $"siteCode must be one of: {string.Join(", ", _sites.Keys)}");
        }
        return site;
    }

    private static void RequireWeekStart(DateOnly week)
    {
        if (!FarmPolicy.IsWeekStart(week))
        {
            throw new ValidationException(
                $"Weeks start on Monday; {Iso(week)} is a {week.DayOfWeek} (try {Iso(FarmPolicy.WeekOf(week))})");
        }
    }

    private static string Day(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Required(string? value, string field, int max)
    {
        var trimmed = value?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new ValidationException($"{field} is required");
        }
        if (trimmed.Length > max)
        {
            throw new ValidationException($"{field} must be {max} characters or fewer");
        }
        return trimmed;
    }

    private static HashSet<string> NormalizeDislikes(IEnumerable<string>? dislikes) =>
        new((dislikes ?? []).Select(d => d.Trim()).Where(d => d.Length > 0), StringComparer.OrdinalIgnoreCase);

    private Member ToMember(MemberState m) => new(
        m.Id,
        m.Name,
        m.Share,
        m.SiteCode,
        m.Dislikes.Select(d => d.ToLowerInvariant()).Order().ToList(),
        m.Holds.Order().ToList(),
        FarmPolicy.MaxHoldsPerSeason - m.Holds.Count,
        m.TimesShorted,
        m.Active,
        m.CreatedAt);

    private Box ToBox(BoxState b)
    {
        var status = b.PickedUpAt is not null ? BoxStatus.PickedUp
            : Today > b.PickupOn ? BoxStatus.Donated
            : BoxStatus.Packed;
        return new Box(b.Id, b.Week, b.MemberId, b.MemberName, b.Share, b.SiteCode, b.PickupOn, status,
            b.PickedUpAt, b.Items, b.Shortages);
    }

    private sealed class MemberState
    {
        public Guid Id { get; init; }
        public required string Name { get; set; }
        public ShareSize Share { get; set; }
        public required string SiteCode { get; set; }
        public required HashSet<string> Dislikes { get; set; }
        public HashSet<DateOnly> Holds { get; } = [];
        public int TimesShorted { get; set; }
        public bool Active { get; set; }
        public DateTimeOffset CreatedAt { get; init; }
    }

    private sealed class WeekState
    {
        public WeekStatus Status { get; set; } = WeekStatus.Open;
        public List<HarvestItem> Harvest { get; } = [];
        public List<BoxState> Boxes { get; } = [];
        public List<LeftoverItem> Leftovers { get; } = [];
    }

    private sealed class BoxState
    {
        public Guid Id { get; init; }
        public DateOnly Week { get; init; }
        public Guid MemberId { get; init; }
        public required string MemberName { get; init; }
        public ShareSize Share { get; init; }
        public required string SiteCode { get; init; }
        public DateOnly PickupOn { get; init; }
        public required IReadOnlyList<BoxItem> Items { get; init; }
        public required IReadOnlyList<string> Shortages { get; init; }
        public DateTimeOffset? PickedUpAt { get; set; }
    }
}
