using Furrowbox.Api.Models;
using Furrowbox.Api.Services;

namespace Furrowbox.Api.Endpoints;

public static class FarmEndpoints
{
    public static IEndpointRouteBuilder MapFarmEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/sites", (ShareFarm farm) => Results.Ok(farm.ListSites()))
            .WithTags("Sites")
            .WithName("ListSites")
            .WithSummary("Pickup sites and their pickup day");

        var members = app.MapGroup("/api/v1/members").WithTags("Members");

        members.MapPost("/", (CreateMemberRequest request, ShareFarm farm) =>
            {
                var member = farm.CreateMember(request);
                return Results.Created($"/api/v1/members/{member.Id}", member);
            })
            .WithName("CreateMember")
            .WithSummary("Sign up a member with a share size, pickup site, and dislikes");

        members.MapGet("/", (string? site, ShareSize? share, string? q, ShareFarm farm) =>
                Results.Ok(farm.ListMembers(site, share, q)))
            .WithName("ListMembers")
            .WithSummary("List members");

        members.MapGet("/{memberId:guid}", (Guid memberId, ShareFarm farm) =>
                Results.Ok(farm.GetMember(memberId)))
            .WithName("GetMember")
            .WithSummary("Get a member with holds left and short history");

        members.MapPatch("/{memberId:guid}", (Guid memberId, UpdateMemberRequest request, ShareFarm farm) =>
                Results.Ok(farm.UpdateMember(memberId, request)))
            .WithName("UpdateMember")
            .WithSummary("Change share size, site, dislikes, or pause the share");

        members.MapPost("/{memberId:guid}/holds", (Guid memberId, HoldRequest request, ShareFarm farm) =>
                Results.Ok(farm.AddHold(memberId, request.Week)))
            .WithName("AddHold")
            .WithSummary("Skip a week (closes two days before the member's pickup day)");

        members.MapDelete("/{memberId:guid}/holds/{week}", (Guid memberId, DateOnly week, ShareFarm farm) =>
                Results.Ok(farm.RemoveHold(memberId, week)))
            .WithName("RemoveHold")
            .WithSummary("Cancel a hold before the cutoff");

        var weeks = app.MapGroup("/api/v1/weeks/{week}").WithTags("Weeks");

        weeks.MapGet("/", (DateOnly week, ShareFarm farm) => Results.Ok(farm.GetWeek(week)))
            .WithName("GetWeek")
            .WithSummary("Harvest list, who is receiving a box, holds, and box status counts");

        weeks.MapPost("/harvest", (DateOnly week, AddHarvestRequest request, ShareFarm farm) =>
            {
                var item = farm.AddHarvest(week, request);
                return Results.Created($"/api/v1/weeks/{week.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}", item);
            })
            .WithName("AddHarvest")
            .WithSummary("Add a crop to the week's harvest list");

        weeks.MapDelete("/harvest/{itemId:guid}", (DateOnly week, Guid itemId, ShareFarm farm) =>
            {
                farm.RemoveHarvest(week, itemId);
                return Results.NoContent();
            })
            .WithName("RemoveHarvest")
            .WithSummary("Remove a crop while the week is open");

        weeks.MapPost("/preview", (DateOnly week, ShareFarm farm) => Results.Ok(farm.Preview(week)))
            .WithName("PreviewPack")
            .WithSummary("Show how boxes would be packed, without locking the week");

        weeks.MapPost("/pack", (DateOnly week, ShareFarm farm) => Results.Ok(farm.Pack(week)))
            .WithName("PackWeek")
            .WithSummary("Pack the boxes and lock the week");

        weeks.MapGet("/boxes", (DateOnly week, string? site, BoxStatus? status, ShareFarm farm) =>
                Results.Ok(farm.ListBoxes(week, site, status)))
            .WithName("ListBoxes")
            .WithSummary("Packed boxes; status reflects the current date");

        var boxes = app.MapGroup("/api/v1/boxes").WithTags("Boxes");

        boxes.MapGet("/{boxId:guid}", (Guid boxId, ShareFarm farm) => Results.Ok(farm.GetBox(boxId)))
            .WithName("GetBox")
            .WithSummary("Get a box");

        boxes.MapPost("/{boxId:guid}/pickup", (Guid boxId, ShareFarm farm) => Results.Ok(farm.PickUp(boxId)))
            .WithName("PickUpBox")
            .WithSummary("Hand a box over on its pickup day");

        return app;
    }
}
