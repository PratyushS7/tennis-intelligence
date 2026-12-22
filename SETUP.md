# Running and releasing Tennis Intelligence

Run commands in the folder containing `TennisIntelligence.csproj`. This is the root of the
standalone website repository, or `TennisIntelligence` inside the wider TennisTracker workspace.
You don't need Android Studio, Python, video files or cloud credentials to try the website.

## Quick check without a database

With the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), use a fresh PowerShell
window with `TENNIS_TEST_POSTGRES` unset:

```powershell
dotnet test .\TennisIntelligence.Tests\TennisIntelligence.Tests.csproj --filter "FullyQualifiedName~PlayerAccountTests|FullyQualifiedName~EditSessionTests|FullyQualifiedName~QuickLogTests|FullyQualifiedName~Today_ReturnVisit|FullyQualifiedName~Today_WeeklyPlan"
```

These automated checks sign in two players, correct visits in separate journals and simulate
a return visit, weekly recap and Sunday reset. Expect zero failures. Migration and concurrent
invite, save and edit tests skip without PostgreSQL. For those tests and backup recovery, use
[the full release rehearsal](#verify-a-candidate).

## Local setup

Install the .NET 10 SDK and [PostgreSQL](https://www.postgresql.org/download/) (18 recommended).
Start a local instance. Create an empty `tennis_local` database owned by your development role,
using pgAdmin or `createdb -h 127.0.0.1 -U <local-role> tennis_local` if the role can create
databases. **Startup applies migrations.** Never point a development checkout at a shared journal
or run the cloud pairing or Neon backup scripts as part of setup.

### Configuration

Use a fresh PowerShell 7.4+ window. Have a local connection string ready, shaped like
`Host=127.0.0.1;Port=5432;Database=tennis_local;Username=<local-role>;Password=<local-password>`.
Choose a separate owner passphrase for this development instance.

```powershell
if ($env:DATABASE_URL) {
    throw 'DATABASE_URL overrides local settings. Use a clean shell.'
} else {
    $env:ConnectionStrings__DefaultConnection = Read-Host 'Local PostgreSQL connection string' -MaskInput
    $env:AppAuth__Password = Read-Host 'Local owner passphrase' -MaskInput
    dotnet run --launch-profile http
}
```

Close the shell after stopping the app with Ctrl+C. For repeat runs you can instead set
`ConnectionStrings:DefaultConnection` and `AppAuth:Password` in .NET user secrets.
The owner password is required even in Development, including for the local pairing server.

### First local walkthrough

1. Open [the local site](http://localhost:5082). Sign in as `owner` using the local owner passphrase.
   **Today** should show a starter drill, not someone else's history.
2. Select **More → My profile → Invite a player → Create invitation**. In a separate private browser
   window, open the same site, select **I have an invitation**, and finish [player setup](README.md#player-accounts).
   Try **Beginner**, **2**, **Solo drills**. Choose **Use this drill** and **Start practising**.
   Today should show *Second serve targets* with a target in the middle of the box.
3. Follow [First practice](README.md#first-practice) with a sample reminder. Reload the player's
   **Today** page and confirm the note appears. The owner's **Journal** should not show it.
4. With a target of two, fill in a second Quick log. In browser developer tools set the network
   offline, tap **Save today's session**, reconnect and tap **Retry save** without reloading.
   Check [This week](README.md#this-week) for **2 of 2** and the recap. **Edit target** to three
   to see the next drill without losing either log.
5. In **Journal**, [edit the first session](README.md#edit-a-session). Add 15 minutes and change
   its reminder. The week should gain 15 minutes but still show two sessions. If the other
   visit has a newer note for the same focus, that note still appears on Today.

To check the local site without creating data, run `.\scripts\Test-Deployment.ps1 -BaseUrl http://localhost:5082`
from a second PowerShell 7.4+ window in the website folder. Expect `Healthy revision local; journal requires sign-in.`
For a hosted site, [check the exact commit](#check-a-running-site).

## AI Coach (Optional)

To enable the AI Coach with Ollama:

```bash
ollama pull llama3.2
ollama serve
```

The app auto-detects Ollama at `http://localhost:11434`. If unavailable, it falls back to rule-based coaching.

## Installing on Phone (PWA)

1. Use a reachable **HTTPS** site. `localhost` on the phone refers to the phone, not your computer.
2. Open its URL in the phone's browser and sign in. The home-screen icon does not enable offline logging.
3. In **Android Chrome**, tap ⋮ → **Add to Home screen**. In **iOS Safari**, tap Share → **Add to Home Screen**.

## Release checklist

**Before pushing:** check `tennis-intelligence` in the [Render dashboard](https://dashboard.render.com/).
Its branch must be `master` and
[Auto-Deploy](https://render.com/docs/deploys#configuring-auto-deploys) must be **Off**. If managed
by a Blueprint, also turn off [automatic sync](https://render.com/docs/infrastructure-as-code#disabling-automatic-sync).
Changing [render.yaml](render.yaml) locally cannot protect the first push. If you can't confirm
the live settings, stop before publishing. Never connect a preview to production data.

| Event | Verification | Deployment |
|---|---|---|
| Pull request or push to `master` | GitHub Actions | None from the workflow |
| Push to `staging` without `STAGING_URL` | GitHub Actions | Skipped during initial setup |
| Push to configured `staging` | GitHub Actions | Only the latest verified branch tip, to staging |
| Manual **Tennis release** run | GitHub Actions | Only on configured `staging`, with the same branch-tip check |
| Production release | Verify the exact revision first | Manual in Render, never from a PR |

### Verify a candidate

Run `pwsh -File .\scripts\Test-Release.ps1` from a clean checkout with PowerShell 7.4+ and a Linux
Docker engine. The [GitHub workflow](.github/workflows/release.yml) runs the same command.
Docker must be able to pull images and restore packages from NuGet. No hosting secrets are needed.

The script builds with .NET 10, runs the full suite (including invitations, onboarding, private
journals and upgrade checks) against temporary PostgreSQL 18, and rejects skipped tests. It starts
the production image on loopback, checks the revision and sign-in redirect, dumps synthetic data,
restores into a fresh database, starts the same image in Staging and checks the restored goal.
The containers, temporary volumes and report are removed afterwards. This does not back up live data.

### Connect staging once

1. After the production checks above and approval to publish, push the reviewed candidate to a
   separate `staging` branch. With no `STAGING_URL` repository variable, only verification runs.
   Require PR review and the verification check on that branch before giving it any deployment secrets.
2. Create a **new empty Neon project** with database `tennis_staging` and a separate role. Do not
   branch from production. Use the direct database URL, not the pooled endpoint, for startup migrations.
3. Once verification passes, create a **separate** Render Blueprint from branch `staging`, path
   [`render.staging.yaml`](render.staging.yaml). Disable automatic sync; do not adopt any existing
   service. Supply only the staging `DATABASE_URL` in Render. The Blueprint generates its own owner
   password. Leave the paired connector unset. Review the plan and costs before the initial deploy.
   Render free hours are shared; staging does not self-ping and may sleep.
4. In GitHub, create the `staging` environment and restrict deployments to the **branch** `staging`.
   Set its `STAGING_DEPLOY_HOOK` secret to the [deploy hook](https://render.com/docs/deploy-hooks)
   from **that new service**. Set the **repository variable** `STAGING_URL` to its HTTPS
   `tennis-intelligence-staging[-suffix].onrender.com` origin. Neither the database URL nor the owner
   password belongs in GitHub. Keep both Render services' built-in auto-deploys off.
5. Push a reviewed change to `staging`. Once the workflow is also on the default branch, you can
   [run **Tennis release** manually](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/manually-run-a-workflow)
   with `staging` selected. Deployments run one at a time. The job checks the branch tip,
   matches the staging service ID to the hook and submits the tested SHA.
   Success requires the live `/api/health` revision and the private Journal sign-in redirect, not
   just Render accepting the request. A rerun skips an already-live revision. Open the site on a
   phone, sign in with staging's own `owner` password and use synthetic players only.

The URL is public; the journal requires sign-in. A free Render restart can invalidate cookies.
Do not use staging for real sessions, videos, health data or production backups.

### Check a running site

Compare the intended commit (full SHA from the verified GitHub run) with the live service. This
probe reads `/api/health` and checks that anonymous `/History` opens the same site's sign-in form.
It does not invoke the deploy hook, sign in, or modify a journal.

```powershell
$url = Read-Host 'HTTPS origin of the site to verify'
$sha = Read-Host 'Full 40-character commit SHA'
.\scripts\Test-Deployment.ps1 -BaseUrl $url -Commit $sha
```

Expect `Healthy revision <sha>; journal requires sign-in.` A passing local test is not a hosted
deployment. The hosting provider sets `RENDER_GIT_COMMIT`; plain local runs report `local`.

| Symptom | First check |
|---|---|
| Site stops before startup | Confirm `AppAuth__Password` is set and the intended database is reachable. Do not paste secrets into logs. |
| No staging job | Check the event, repository, `staging` branch and **repository** variable `STAGING_URL`. A PR never deploys. |
| Staging refuses to start | Verify `ASPNETCORE_ENVIRONMENT=Staging`, database `tennis_staging` and no `Connector__ApiKey`. Do not loosen the checks. |
| Hook refused or wrong service | Confirm the `staging` **environment** secret and the URL belong to the same staging service. Never substitute production's hook. |
| Healthy site, wrong revision | Compare `/api/health` with the latest verified branch tip and Render deploy logs. A queued deploy is not a completed one. |

### Production is manual

1. Promote only the reviewed, verified staging commit. Keep production auto-deploy and Blueprint
   auto-sync off. Stop writes and take a fresh [Neon backup](README.md#durable-cloud-database-and-backups).
   Restore it to a **new, access-controlled recovery database**, not staging or production.
   Use `pg_restore --exit-on-error --no-owner --no-privileges --dbname <recovery-db> <backup.dump>`
   with the recovery host and role configured. Verify migration history and journal counts.
2. For the first account migration, take every old instance, including pairing helpers, offline before
   the new build can connect. Render's rolling replacement alone is not sufficient. If exclusive
   cutover is not possible, stop here. Use Render's **Manual Deploy → Deploy a specific commit**.
3. Run `.\scripts\Test-Deployment.ps1 -BaseUrl <production-https-origin> -Commit <full-tested-sha>`.
   Check owner sign-in and known history before resuming writes. For a failed release, prefer a
   forward fix. Only roll back code when it supports the current schema and ownership rules.
   `SessionEditRevision` refuses to downgrade a journal with corrected visits. Never reset
   those revisions: older forms could overwrite or delete newer work. `QuickLogReceipts` also
   refuses downgrade once a form has been saved, even if the visit has since been deleted.
   Never redirect `/practice/SaveQuickLog` to an older save handler: it cannot identify retries.
   Never point a single-user build at a migrated database. For recovery, freeze writes, retain the
   failed database, restore the backup separately and reconcile later writes before switching.
