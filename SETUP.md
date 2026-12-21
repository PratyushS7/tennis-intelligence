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
