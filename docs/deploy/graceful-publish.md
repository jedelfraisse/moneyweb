# Graceful publish

MoneyWeb deploys from GitHub Actions over FTPS to IIS (push to `release`, see `.github/workflows/deploy.yml`). These
steps keep a deploy from cutting anyone off mid-edit: people get a warning first, see a friendly page while the update
runs, and their page comes back on its own afterwards.

Help articles for users live in `MoneyWeb.Blazor/Help` (shown at /help); this folder is for developer notes.

Adapted from the same setup in another project of ours that also deploys from GitHub Actions to IIS.

## Deploy order

1. Build and publish.
2. **Announce the update** (`.github/scripts/announce_update.py`):
   - Every open page shows a countdown banner.
   - The site replies with how many people have it open.
   - If anyone does, the deploy waits `WARN_SECONDS` (30) so they can finish what they're typing.
3. **Put the site offline:** upload `app_offline.htm`, so IIS answers every request with the "MoneyWeb is updating" page (a 503).
4. Upload the new files over FTPS.
5. **Bring the site back:** delete `app_offline.htm`.
6. **Health check:** call `/health` until it answers 200, up to 24 tries 5 seconds apart. Under IIS the app only starts on its first request, so this is also what starts it and runs the database migrations, instead of the first visitor waiting for them.

If the announcement gets no answer (an older build without the endpoint, or the site is down), the deploy carries on
without a warning. It never fails the deploy.

## The pieces

| Piece | Where | What it does |
|---|---|---|
| Update notice | `MoneyWeb.Blazor/Services/UpdateNotice.cs` (`UpdateNotice`) | In memory, per process: "offline at" time and a `Changed` event. The restart from the publish clears it. A notice more than 5 minutes past due is ignored, which covers a deploy that announced and then failed. |
| Who's connected | same file (`ActiveCircuitTracker`, `TrackingCircuitHandler`) | Tracks open Blazor circuits. Counts each signed-in person once, however many tabs, plus each anonymous tab such as the sign-in page. Admins count too. |
| Countdown banner | `Components/Shared/UpdateNoticeBanner.razor`, rendered from `MainLayout` as its own interactive island | Yellow bar fixed to the top: "MoneyWeb is being updated in N seconds…", then "…now". Style is in `wwwroot/app.css`. |
| Announce endpoint | `POST /maintenance/update-notice?seconds=30` in `Program.cs` | Shows the banner and replies with the connected count as a plain number plus CRLF. If nobody is connected the banner says "now", so it never promises a countdown the deploy won't wait for. |
| Who may announce | `UpdateNoticeGate` in `UpdateNotice.cs` | The deploy uploads a random one-time token over FTPS to the content root (`update-notice.token`, which ASP.NET Core never serves) and sends the same token in an `X-Update-Token` header. The token must be under 15 minutes old and is deleted once used. Anything else gets a bare 404, so nobody without the FTP login can put banners on people's screens. Nothing to configure. |
| Offline page | `MoneyWeb.Blazor/_app_offline.htm`, uploaded as `app_offline.htm` | Inline CSS and JS only, because nothing else from the site can load. Checks every 5 seconds and reloads when the site answers anything but 503. After a minute it shows "Still updating (N min)". |
| Reconnect box | `Components/Layout/ReconnectModal.razor` + `.razor.js` | When the connection drops it says "MoneyWeb is being updated" if the banner was showing or `/health` answers 503. A rejected circuit (the server restarted) reloads at once. Once Blazor gives up retrying, it polls `/health` every 4 seconds and reloads when the site is back. Reloads keep the URL. |
| `/health` | `Program.cs` (production) and ServiceDefaults (development) | Answers "OK". The Aspire defaults only map it in Development, so production maps its own. |

## Gotchas we hit (here and in the other project)

- **POST needs a body:** IIS refuses a POST with no body (411), so the script sends an empty one.
- **FTPS uploads:** the host resets the data connection during the TLS close handshake, so `storbinary()` fails even though the file arrived. Upload with `transfercmd`, `sendall`, close, then `voidresp()`, as both the offline-page step and the token upload do.
- **Rejections:** a refused announcement must be a bare 404. Through the not-found page, the POST was re-run as a page request and came back as a 400.
- **Old builds:** a build without the endpoint just answers 404, and the deploy carries on without a warning.

## Testing locally

Run the app (`dotnet run --project MoneyWeb.Blazor --launch-profile https`), then:

```bash
T=$(openssl rand -hex 32); printf '%s' "$T" > MoneyWeb.Blazor/update-notice.token
curl -sk -X POST --data '' -H "X-Update-Token: $T" "https://localhost:7279/maintenance/update-notice?seconds=30"
```

The reply is the number of people connected. Open pages show the banner; with nobody connected it says "being updated
now". Stale notices clear themselves 5 minutes after the time they announced, or when the app restarts.
