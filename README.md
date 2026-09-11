# 🎾 Tennis Intelligence

A personal tennis development companion. Define goals, track progress session by session, and get AI-powered coaching that adapts to your journey.

## Quick Start

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [PostgreSQL](https://www.postgresql.org/download/) running locally

### Setup

1. **Start PostgreSQL** on `localhost:5432`

2. **Update the connection string** (if your credentials differ) in `appsettings.json`:
   ```json
   "ConnectionStrings": {
     "DefaultConnection": "Host=localhost;Port=5432;Database=tennis_intelligence;Username=postgres;Password=postgres"
   }
   ```

3. **Run the app**:
   ```bash
   cd TennisIntelligence
   dotnet run
   ```

4. **Open in browser**: `http://localhost:5082`

The database is created and migrated automatically on first run.

## Core Concept

Tennis Intelligence follows a **goal-centric development loop**:

1. **Define goals** — what aspects of your game you want to improve
2. **Log sessions** — record how each goal felt during play
3. **Track progress** — see your journey from struggling to clicking
4. **Get coaching** — AI adapts advice to your active goals and patterns

## Features

### 🎯 Goals Hub
- Create development goals with categories (Technique, Tactical, Mental, Fitness, Fundamentals)
- Track progress via emoji timeline (😤 Struggled → 😐 Okay → ✅ Clicked)
- Soft cap of 5 active goals to maintain focus
- Mark goals as completed or archive them
- Detailed view per goal with full check-in history

### 📝 Log Session
- Date, duration, session type (Practice/Match/Drill/Hitting), format (Singles/Doubles)
- Emoji session rating (😫 to 🔥)
- Body feel check (💪 Good / 👌 Okay / 🩹 Sore)
- **Goal check-ins** — toggle which goals you worked on, rate how they felt, add notes
- Energy before/after tracking
- Match context (opponent level, play style, mental state, result) — collapsible
- Legacy breakdown & body detail tracking — collapsible

### 📋 Session History
- All sessions with ratings, energy, focus results
- Desktop table + mobile card views
- Session deletion

### 🤖 AI Coach
- Multi-turn chat with Ollama LLM (llama3.2) or rule-based fallback
- Context-aware: sees your goals, session history, match patterns, and app usage
- Quick prompts for common questions
- Adapts advice to your active development goals

#### Coaching evidence

Heart-rate zones, recovery and late-session drift describe the recorded trace, not technique,
fitness, the cause of pain, or clearance to train. Drift does not establish that play stayed
constant. Next-session suggestions are optional checks of effort and accuracy, not instructions
to extend hard work or push through fatigue. Pain takes priority over drill requests.
The Ollama prompt carries the same limits; generated replies are not independently verified.

### 📊 Dashboard
- Session streak, total sessions, avg energy, active goal count
- Weekly session goal progress bar
- Session trends chart (energy, with optional body data overlay)
- Recent sessions table

### 📈 Interaction Tracking
- Automatic page view logging via global filter
- Semantic action tracking (sessions logged, goals created, coach questions)
- Usage data feeds into AI coaching for personalized engagement nudges

### ⌚ Wearable Imports
- Imports versioned JSON packages produced by phone and file connectors
- Preserves source identity and raw payloads
- Safely handles repeated imports and Health Connect/Samsung identity changes without duplicates
- Reports inserted, updated, unchanged, and rejected records
- Supports workout heart-rate timelines, daily activity/recovery/sleep summaries, and body measurements
- Test packages are available at `samples/wearable-import-v1.json` and `samples/wearable-import-v2.json`

### Android connector API

The native companion app is in `../AndroidConnector`. It reads Samsung Health-compatible tennis workouts through Health Connect and sends the same package to:

```text
POST /api/connectors/workouts
X-Connector-Key: <configured key>
```

Configure the key through an environment variable rather than source control:

```powershell
$env:Connector__ApiKey = "generate-a-long-random-value"
$env:ASPNETCORE_URLS = "http://0.0.0.0:5082"
dotnet run --no-launch-profile
```

Binding to `0.0.0.0` allows a physical phone on the same network to connect. The connector permits plain HTTP only in debug builds; release builds require HTTPS.

Open `AndroidConnector` in Android Studio, grant the requested Health Connect permissions, and enter this computer's LAN URL plus the configured connector key. See `AndroidConnector/README.md` for full setup details.

#### Session feedback

The phone's **Log a past session** action lists finished, unlogged tennis workouts, including
those older than the seven-day automatic reminder window. Syncing a workout does not save feedback;
the user must submit the separate session form.

All feedback routes require the same `X-Connector-Key`:

| Route | Purpose |
|---|---|
| `GET /api/connectors/pending-log` | Newest unlogged tennis workout from the past seven days |
| `GET /api/connectors/session-log-options?offset=0` | Historical options, 20 per page, with nullable `nextOffset` |
| `POST /api/connectors/session-log` | Save rating, breakdown areas, and focus for a workout |
| `GET /api/connectors/workouts?offset=0` | Finished tennis workouts, including logged sessions, 20 per page |

The workout-history route returns newest first with `workoutId`, `startedAt`, `durationMinutes`,
nullable `sessionId`, and nullable `nextOffset`. It requires the same connector key and provides
metadata for optional device-local video links only; it does not upload video.

Options are ordered by workout start time and then id, both descending. Restart pagination after
saving or syncing because the unlogged set may have changed. A successful save returns `sessionId`;
resubmitting a logged workout returns HTTP 409 with its existing `sessionId` instead of duplicating it.
The reminder cutoff does not prevent manual saves. Failed requests must be shown as errors, not
as an empty list or a successful save.

Energy and session type are optional: the phone does not collect them, so new phone feedback
saves both as `null`. Home quick-log also leaves these uncollected fields unknown. The full
web form starts with neither selected and retains explicitly supplied values, including energy
5 (the existing Normal mapping). Averages use only verified, non-null energy, with reported sample counts
in coaching context; empty averages display **Not reported**, charts use JSON `null` gaps,
and incomplete comparison windows do not produce an energy-trend claim.

Migration `20260910214431_SessionFeedbackProvenance` makes `Sessions.EnergyLevel` nullable and
adds per-field source metadata: NotReported (0), UserReported (1), Unverified (2).
`SessionType` already was nullable. Deploy this schema with the application (startup applies migrations).
**Historical raw values are never rewritten.** The candidate predicate
`ExternalWorkoutId IS NOT NULL AND EnergyLevel = 5 AND SessionType = 'Practice'` is not safe:
there is no session-edit route, but the manual create route binds the session model and can
create linked sessions with genuine values. Older unlinked quick logs are also indistinguishable
from manual entries. Instead, the metadata migration marks **every historical energy 5** and
**every historical type Practice** Unverified, independently and regardless of workout linkage.
Other non-null energy and nonempty types are marked UserReported: the inspected phone, quick-log,
and full-web writers only synthesized 5 and Practice, not those other values. Missing fields stay
NotReported. New full-web saves mark supplied fields UserReported, including 5 and Practice.

Unverified raw values are labelled in history, insights, home and goal details but excluded from
coaching values, averages, trends and charts; prompts explicitly count the exclusions.
This conservatively excludes some genuinely reported historical 5/Practice too. Reinstating those
requires independent confirmation; there is no confirmation UI yet. Downgrade refuses data for
which removing this metadata would lose the distinction, rather than silently restoring false certainty.

The connector route tests use an isolated in-memory database by default:

```powershell
dotnet test .\TennisIntelligence.Tests\TennisIntelligence.Tests.csproj --filter "FullyQualifiedName~SessionLogEndpointTests|FullyQualifiedName~CoachingTrustTests"
```

Set `TENNIS_TEST_POSTGRES` to a local PostgreSQL connection to also exercise the import transaction
and concurrent-save unique constraint, plus migration preservation and non-lossy rollback.
The fixture accepts only loopback hosts, creates a randomly
named test database per case, and deletes it afterwards; it never uses the configured application
database. It applies the actual migrations; coach tests replace only outgoing Ollama HTTP.
The PostgreSQL role needs permission to create databases.

### Durable cloud database and backups

Production uses a Neon PostgreSQL connection supplied through `DATABASE_URL`; no database
credentials are committed. After authenticating the Neon CLI and selecting the project, run:

```powershell
.\scripts\Configure-NeonBackup.ps1
```

This stores the connection URL encrypted with Windows DPAPI for the current user, creates an
initial PostgreSQL custom-format backup, and registers a daily backup task. Backups are written
to `OneDrive\TennisTrackerBackups` when OneDrive is available, otherwise to
`Documents\TennisTrackerBackups`.

To pair the Android connector without copying the cloud connector key, run:

```powershell
.\scripts\Start-CloudPairing.ps1
```

Scan the local QR page with the phone camera. The QR targets the production HTTPS service while
the connector secret remains available only in the local process and Android encrypted storage.

## Tech Stack

- **Backend**: ASP.NET Core 10 (Razor Pages)
- **Database**: PostgreSQL with EF Core 10 (Npgsql), managed via migrations
- **AI**: Ollama (local LLM) with rule-based fallback coach
- **UI**: Bootstrap 5, mobile-first responsive design
- **No authentication** — single-user personal app

## Architecture

See [ARCHITECTURE.md](ARCHITECTURE.md) for detailed design decisions and data model documentation.
