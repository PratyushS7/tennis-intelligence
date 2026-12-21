# Local Setup Guide

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [PostgreSQL 18](https://www.postgresql.org/download/) (or 15+)
- [Ollama](https://ollama.com/) (optional, for AI Coach)

## Database Setup

Use a separate PostgreSQL development instance on `localhost:5432`. Startup applies migrations.
Before upgrading an existing database, take a backup and stop older instances of the app.

## Configuration

From the website directory, set `ConnectionStrings:DefaultConnection` and `AppAuth:Password`
in .NET user secrets or the ignored `appsettings.Development.json`. Alternatively set
`ConnectionStrings__DefaultConnection` and `AppAuth__Password` in the process environment.
Keep `DATABASE_URL` unset for local development: it takes precedence over the connection string.

The owner password is required even in Development, including for the local pairing server.
Use a unique, private passphrase. Do not put it in tracked files or share it with invited players.

## Running the App

```bash
cd TennisIntelligence
dotnet run
```

The app starts at **http://localhost:5082**. Sign in as `owner` and use **My profile → Invite a player**
to create a single-use code. Players select **I have an invitation** and choose their own credentials.
See [Player accounts](README.md#player-accounts). Use HTTPS for access from other devices.

## AI Coach (Optional)

To enable the AI Coach with Ollama:

```bash
ollama pull llama3.2
ollama serve
```

The app auto-detects Ollama at `http://localhost:11434`. If unavailable, it falls back to rule-based coaching.

## Installing on Phone (PWA)

1. Make sure the app is accessible (locally or deployed to cloud)
2. Open the URL in your phone's browser
3. **Android Chrome**: tap ⋮ → "Add to Home Screen"
4. **iOS Safari**: tap Share → "Add to Home Screen"

## Release checklist

**Before pushing:** check the live production service in Render. Its branch must be `master` and
[Auto-Deploy](https://render.com/docs/deploys#configuring-auto-deploys) must be **Off**. If managed
by a Blueprint, also turn off [automatic sync](https://render.com/docs/infrastructure-as-code#disabling-automatic-sync).
Changing `render.yaml` locally cannot protect the first push. Never connect a preview to production data.

### Verify a candidate

Run `pwsh -File .\scripts\Test-Release.ps1` from a clean checkout with PowerShell 7.4+ and a Linux
Docker engine. The [GitHub workflow](.github/workflows/release.yml) runs this same command for PRs,
pushes to `staging` and `master`, and manual runs. No provider credentials are needed.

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
5. Push a change to `staging` or run **Tennis release** on that branch. The serialized deploy job
   checks the branch tip, matches the staging service ID to the hook and submits the tested SHA.
   Success requires the live `/api/health` revision and the private Journal sign-in redirect, not
   just Render accepting the request. A rerun skips an already-live revision. Open the site on a
   phone, sign in with staging's own `owner` password and use synthetic players only.

The URL is public; the journal requires sign-in. A free Render restart can invalidate cookies.
Do not use staging for real sessions, videos, health data or production backups.

### Production is manual

1. Promote only the reviewed, verified staging commit. Keep production auto-deploy and Blueprint
   auto-sync off. Stop writes and take a fresh [Neon backup](README.md#durable-cloud-database-and-backups).
   Confirm it restores with `pg_restore --exit-on-error --no-owner --no-privileges` to a **new,
   access-controlled recovery database**, not staging. Verify the migration history and journal counts.
2. For the first account migration, take every old instance, including pairing helpers, offline before
   the new build can connect. Render's rolling replacement alone is not sufficient. If exclusive
   cutover is not possible, stop here. Use Render's **Manual Deploy → Deploy a specific commit**.
3. Run `.\scripts\Test-Deployment.ps1 -BaseUrl <production-https-origin> -Commit <full-tested-sha>`.
   Check owner sign-in and known history before resuming writes. For a failed release, prefer a
   forward fix. Only roll back code when it supports the current schema and ownership rules.
   Never point a single-user build at a migrated database. For recovery, freeze writes, retain the
   failed database, restore the backup separately and reconcile later writes before switching.
