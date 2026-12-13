# flaskeinnsamling

The published site (GitHub Pages) is in Norwegian; code and docs are in English. See [docs/deploy.md](docs/deploy.md) for deployment.

## Contributing

`main` is protected, so direct pushes are rejected. Work on a short-lived branch and open a pull request to `main`. PRs are squash-merged only (linear history), and the CI check `build-and-test` must pass before merging. Merging to `main` deploys the API and updates GitHub Pages.

```powershell
git switch -c <topic>
git commit -am "Describe the change"
git push -u origin <topic>
gh pr create --fill
gh pr merge --squash --auto --delete-branch
git switch main; git pull
```

## Backend

The API lives in `src/` (Aspire 13.6, .NET 10) and stores season data in Azure Table Storage (Azurite locally).

- `src/Flaskeinnsamling.AppHost` – Aspire AppHost (the resource is named `api`)
- `src/Flaskeinnsamling.Api` – minimal API
- `src/Flaskeinnsamling.ServiceDefaults` – shared health checks/telemetry

### Run locally

Requires the .NET 10 SDK, the Aspire CLI and Docker (for Azurite).

```powershell
# One-time setup: local admin key (pick your own value, never commit it)
dotnet user-secrets set "Parameters:admin-api-key" "<local-key>" --project src/Flaskeinnsamling.AppHost
aspire start
aspire wait api
aspire stop
```

The API (Azure Table Storage) is the **master** for all season data. There are no season files in the repo and nothing is imported on startup: startup only creates missing tables and never touches existing rows. Seasons are created and edited through the admin page [`admin.html`](admin.html) (or the admin endpoints below). Use its "Last ned sesongen" button to take a JSON backup.

The public pages ([`rodekart.html`](rodekart.html), [`vaktliste.html`](vaktliste.html), [`kontakt.html`](kontakt.html)) keep an embedded snapshot as an offline fallback, render it first, and re-render with API data when it arrives (timeout 15 s, to cover cold starts).

### Endpoints

| Method | Path | Description |
| --- | --- | --- |
| GET | `/api/seasons` | List of seasons, e.g. `["2026-27"]` |
| GET | `/api/seasons/{season}` | The whole season (`collections`, `handouts`, `notices`, `contacts`, `vipps`, `housing`, `korps`, `assignments`, `reception`). `housing` (mailbox counts) is only included when a valid `X-Admin-Key` is sent; a wrong key returns `401` |
| PUT | `/api/seasons/{season}` | Replaces the whole season (import). Admin |
| GET | `/api/seasons/{season}/rodeark.pdf` | Printable rodeark (PDF), rendered on request with QuestPDF and server-drawn Kartverket maps: an overview page with every assigned rode, its mailbox count (`housing`) and names, then one A4 sheet per assigned rode (map and names, no mailbox counts). Maps are greyscale (`topograatone`) by default; `?color=true` uses colour `topo` tiles and a bottle-green rode outline (invalid values give 400). Shows only the upcoming collection (first date on or after today in Europe/Oslo, else the last). Admin (download it from `admin.html`). The first request after a start can take ~30–60 s while map tiles are fetched; maps are then cached in memory. Set `Rodeark__Tiles=off` to render without tiles (tests) |
| GET | `/api/seasons/{season}/assignments` | `{"2001": ["Name"]}` |
| PUT | `/api/seasons/{season}/assignments/{rode}` | Body `["Name"]`; an empty list deletes. Admin |
| GET | `/api/seasons/{season}/reception` | `{"2026-10-21": {"17:00-18:30": ["Name"]}}` |
| PUT | `/api/seasons/{season}/reception/{date}/{slot}` | Body `["Name"]`; an empty list deletes. Admin |

Admin calls require the `X-Admin-Key` header. Without a valid key the API returns `401`. Only names are stored; addresses, birth dates and parent info are discarded.