# Furrowbox

Furrowbox is an ASP.NET Core API for a farm's weekly vegetable share (CSA). Members sign up for a small or full share at a pickup site; each week the farm lists the harvest, and Furrowbox packs it into boxes — fairly when a crop runs short, with swaps for crops a member won't eat, and the rest sent to the market table.

## Stack

- .NET 10 minimal APIs
- `TimeProvider` for every date-based rule
- In-memory store
- Swagger UI (Development)
- xUnit + `WebApplicationFactory`

## Features

- Pickup sites with their own pickup day (Barn on Tuesday, Library on Thursday)
- Members with a share size (small = one portion of each crop, full = two), a pickup site, and dislikes
- Weekly harvest list: crop, unit, quantity, and the small-share portion
- Box packing:
  - every member gets each crop they don't dislike, one portion per share unit
  - when a crop runs short, members shorted in earlier weeks are served first, then by name; whole portions only
  - a disliked crop is swapped for whichever crop has the most portions left
  - leftovers go to the market table
- Preview a week's boxes at any time; packing locks the week and remembers who was shorted
- Holds: skip up to 4 weeks a season, closing at midnight two days before the member's pickup day
- Pickup happens on the box's pickup day only; boxes not collected by then are donated
- Paused shares get no boxes and need no holds
- JSON errors: 400 validation, 404 not found, 409 conflicts
- Demo members, a finished week, and next week's harvest seeded in Development, dated relative to today

## Architecture

```
Client
  │
  ▼
Minimal API endpoints (FarmEndpoints)
  │
  ▼
ShareFarm (members, weeks, holds, pickups; one lock)
  │        ├── BoxPacker   (pure allocation: fairness, swaps, leftovers)
  │        └── FarmPolicy  (share units, pickup days, hold cutoff)
  ▼
TimeProvider
```

`BoxPacker` is a pure function from members and harvest to boxes, so the packing rules are tested without the web host.

## Project layout

```
furrowbox/
├── Furrowbox.slnx
├── requests.http
├── src/Furrowbox.Api/
│   ├── Endpoints/
│   ├── Errors/
│   ├── Models/
│   ├── Services/      # ShareFarm, BoxPacker, FarmPolicy
│   └── Program.cs
└── tests/Furrowbox.Api.Tests/
```

## Requirements

- .NET 10 SDK

## Setup

```bash
git clone https://github.com/<your-username>/furrowbox.git
cd furrowbox
dotnet restore
```

## Run

```bash
dotnet run --project src/Furrowbox.Api
```

- Swagger: http://localhost:5000/swagger
- Health: http://localhost:5000/health

## API overview

| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/health` | Liveness check |
| `GET` | `/api/v1/sites` | Pickup sites and days |
| `GET` | `/api/v1/members` | List members (`site`, `share`, `q`) |
| `POST` | `/api/v1/members` | Sign up a member |
| `GET` | `/api/v1/members/{id}` | Member with holds left and times shorted |
| `PATCH` | `/api/v1/members/{id}` | Change name, share, site, dislikes, or pause |
| `POST` | `/api/v1/members/{id}/holds` | Skip a week: `{ "week": "2026-12-14" }` |
| `DELETE` | `/api/v1/members/{id}/holds/{week}` | Cancel a hold before the cutoff |
| `GET` | `/api/v1/weeks/{monday}` | Harvest, members receiving, holds, box counts |
| `POST` | `/api/v1/weeks/{monday}/harvest` | Add a crop |
| `DELETE` | `/api/v1/weeks/{monday}/harvest/{itemId}` | Remove a crop while the week is open |
| `POST` | `/api/v1/weeks/{monday}/preview` | See the boxes without locking |
| `POST` | `/api/v1/weeks/{monday}/pack` | Pack and lock the week |
| `GET` | `/api/v1/weeks/{monday}/boxes` | Boxes (`site`, `status`) |
| `GET` | `/api/v1/boxes/{id}` | One box |
| `POST` | `/api/v1/boxes/{id}/pickup` | Hand the box over on pickup day |

Weeks are identified by their Monday (`2026-12-07`); any other date returns a 400 that suggests the right Monday.

### Example

```bash
curl -X POST http://localhost:5000/api/v1/weeks/2026-12-07/preview
```

```json
{
  "boxes": 5,
  "shares": 8,
  "onHold": ["Elif Kaya"],
  "boxList": [
    {
      "memberName": "Ben Okafor",
      "share": "Small",
      "pickupOn": "2026-12-08",
      "items": [
        { "crop": "Carrots", "unit": "lb", "quantity": 1, "note": null },
        { "crop": "Winter squash", "unit": "each", "quantity": 1, "note": null },
        { "crop": "Salad mix", "unit": "lb", "quantity": 0.5, "note": null },
        { "crop": "Carrots", "unit": "lb", "quantity": 1, "note": "swap for Kale" }
      ],
      "shortages": []
    }
  ],
  "marketTable": [
    { "crop": "Kale", "unit": "bunch", "quantity": 1 },
    { "crop": "Carrots", "unit": "lb", "quantity": 4 },
    { "crop": "Winter squash", "unit": "each", "quantity": 3 }
  ]
}
```

(Trimmed to one box.)

## Seed data

| Member | Share | Site | Notes |
|--------|-------|------|-------|
| Ada Moreno | Full | Barn | Didn't collect last week's box — it was donated |
| Ben Okafor | Small | Barn | Dislikes kale |
| Chloe Tran | Full | Library | Comes up short on salad mix next week |
| Dev Shah | Small | Library | Dislikes winter squash |
| Elif Kaya | Small | Barn | Dislikes beets; on hold next week |
| Farah Nadeem | Full | Library | Shorted on beets last week, so served first next time |

Next week's harvest: kale, carrots, winter squash, and only 3 lb of salad mix for 8 share units.

## Tests

```bash
dotnet test
```

## License

MIT
