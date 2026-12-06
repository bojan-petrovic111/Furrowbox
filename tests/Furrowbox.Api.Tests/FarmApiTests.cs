using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Furrowbox.Api.Models;

namespace Furrowbox.Api.Tests;

public sealed class HealthTests : IClassFixture<FurrowboxApiFactory>
{
    private readonly HttpClient _client;

    public HealthTests(FurrowboxApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Health_ReturnsOk()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());
        Assert.Equal("Furrowbox", body.GetProperty("service").GetString());
    }
}

public sealed class FarmApiTests : IClassFixture<FurrowboxApiFactory>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly FurrowboxApiFactory _factory;
    private readonly HttpClient _client;

    public FarmApiTests(FurrowboxApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    public Task InitializeAsync()
    {
        _factory.Farm.Clear();
        _factory.Clock.Set(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.Zero));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;

    private async Task<Member> JoinAsync(string name, string share, string site, params string[] dislikes)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/members", new { name, share, siteCode = site, dislikes });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadAsync<Member>(response);
    }

    [Fact]
    public async Task Sites_ListPickupDays()
    {
        var sites = await _client.GetFromJsonAsync<List<Site>>("/api/v1/sites", JsonOptions);
        Assert.Equal(["BARN", "LIBRARY"], sites!.Select(s => s.Code));
        Assert.Equal(DayOfWeek.Tuesday, sites![0].PickupDay);
    }

    [Fact]
    public async Task HarvestPackAndPickup_ThroughTheApi()
    {
        var ben = await JoinAsync("Ben Okafor", "Small", "BARN", "kale");
        await JoinAsync("Ada Moreno", "Full", "BARN");

        var hold = await _client.PostAsJsonAsync($"/api/v1/members/{ben.Id}/holds", new { week = "2026-11-23" });
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        Assert.Equal(3, (await ReadAsync<Member>(hold)).HoldsLeft);

        foreach (var crop in new[] { ("Kale", 6m, 1m), ("Carrots", 10m, 1m) })
        {
            var added = await _client.PostAsJsonAsync("/api/v1/weeks/2026-11-16/harvest",
                new { crop = crop.Item1, unit = "bunch", quantity = crop.Item2, smallPortion = crop.Item3 });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        var packed = await _client.PostAsync("/api/v1/weeks/2026-11-16/pack", null);
        Assert.Equal(HttpStatusCode.OK, packed.StatusCode);
        var plan = await ReadAsync<PackPlan>(packed);
        Assert.Equal(WeekStatus.Packed, plan.Status);
        var benBox = plan.BoxList.Single(b => b.MemberName == "Ben Okafor");
        Assert.Contains(benBox.Items, i => i is { Crop: "Carrots", Note: "swap for Kale" });

        var again = await _client.PostAsync("/api/v1/weeks/2026-11-16/pack", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        _factory.Clock.Set(new DateTimeOffset(2026, 11, 17, 16, 0, 0, TimeSpan.Zero));
        var pickup = await _client.PostAsync($"/api/v1/boxes/{benBox.Id}/pickup", null);
        Assert.Equal(BoxStatus.PickedUp, (await ReadAsync<Box>(pickup)).Status);

        var week = await _client.GetFromJsonAsync<WeekView>("/api/v1/weeks/2026-11-16", JsonOptions);
        Assert.Equal(1, week!.BoxesByStatus["PickedUp"]);
        Assert.Equal(1, week.BoxesByStatus["Packed"]);
    }

    [Fact]
    public async Task Errors_ComeBackAsJson()
    {
        var badSite = await _client.PostAsJsonAsync("/api/v1/members", new { name = "Dev", share = "Small", siteCode = "PIER" });
        Assert.Equal(HttpStatusCode.BadRequest, badSite.StatusCode);
        var body = await badSite.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Validation Error", body.GetProperty("title").GetString());

        var tuesday = await _client.GetAsync("/api/v1/weeks/2026-11-17");
        Assert.Equal(HttpStatusCode.BadRequest, tuesday.StatusCode);

        var notADate = await _client.GetAsync("/api/v1/weeks/next-week");
        Assert.Equal(HttpStatusCode.BadRequest, notADate.StatusCode);

        var missing = await _client.PostAsync($"/api/v1/boxes/{Guid.NewGuid()}/pickup", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var empty = await _client.PostAsync("/api/v1/weeks/2026-11-16/preview", null);
        Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
    }
}
