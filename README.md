# 🎾 Tennis Intelligence

A private tennis practice journal. Pick one thing to work on, log how it felt and bring your
last reminder back on court. You don't need a watch, video, or an AI service.

## Start here

| I want to... | Start with |
|---|---|
| Join or invite a player | [Player accounts](#player-accounts) |
| Try the app without recording a match | [First practice](#first-practice) |
| Plan my next visit and see my progress | [This week](#this-week) |
| Fix minutes or a reminder without deleting a visit | [Edit a session](#edit-a-session) |
| Add the website to my phone | [Home-screen setup](SETUP.md#installing-on-phone-pwa) |
| Test the practice loop without PostgreSQL | [Quick check](SETUP.md#quick-check-without-a-database) |
| Run the website in a browser | [Local setup](SETUP.md#local-setup) |
| Find the code behind a screen | [Developer map](ARCHITECTURE.md#developer-map) |
| Publish a change or diagnose a failed rollout | [Release checklist](SETUP.md#release-checklist) |
| Connect the owner's Android device | [Connector API](#android-connector-api) |
| Document a change | [Keeping the guides current](#keeping-the-guides-current) |

These instructions describe this checkout. A local commit or a successful build does **not** mean
that the hosted site is running it. See [how to check a release](SETUP.md#check-a-running-site).

## First practice

1. **Before play:** On **Today**, keep the focus you chose at sign-up or tap **Change focus**.
   Pick a drill like *Five in a row*, reuse an active goal or enter your own cue.
2. **After play:** Open **Quick log**, set the minutes and select how the focus felt.
   Under **Remember next time**, try *Aim crosscourt and count five*. Tap **Save today's session**.
3. **Next time:** Reopen **Today**. Look for **Your last note** and up to two check-ins for that
   focus. In **Journal**, **Use this focus** brings an earlier, still-active goal back to Today.

**Didn't try it** saves the session and any reminder without rating the goal. **No goal today**
keeps a note with the session only. Use **More → Detailed log** for a different date or several goals.

**Weak connection?** Leave Quick log open. If you see **Retry save**, reconnect and tap it.
Even if the first save went through, the same form counts once. **Check Journal** before starting
over. Open a fresh Quick log for a second visit, even on the same day. Unsaved drafts stay only
in the open tab, not in offline storage. A retry after midnight keeps the day you first tapped
Save. Use **Detailed log** if an unsaved practice is more than a day old.

These are your impressions, not technique scores. This website does not analyse video.

## This week

Set **Sessions per week** in **My profile** and choose a focus on **Today**. The plan suggests
what to try, not which days you must play. For example, with two sessions and *Second serve targets*
at intermediate level:

1. Try five wide second serves from each side. Expand **After your next check-in** to preview the next drill.
2. Save a check-in with **Quick log**. At **1 of 2 sessions**, repeat the set using your last note.
3. At **2 of 2**, **Weekly recap** shows your minutes and how often you checked in on this focus.
   Keep it for next week or tap **Change focus**. Extra sessions are welcome and shown separately.

Every logged session counts once, including **Didn't try it** and **No goal today**. Only a
check-in on the chosen focus advances its drill. Changing the target, backdating a log or deleting
a session updates the plan. Progress resets on Sunday in your local time; the focus and reminder stay.

## Edit a session

Open **Journal → Edit session** (**Edit** in the desktop table). Correct the minutes, change
how a recorded focus felt, or update a note. **Save changes** returns to the same journal;
**Cancel** leaves it alone. Today and the weekly recap use the corrected entry, not a second visit.

For a single focus without a separate session note, you can switch between **Didn't try it**
and a rating. The reminder stays with that focus. With multiple goals or a separate session
note, edit the ratings and notes individually instead. An edit never moves a visit to a
different day or goal, changes your current focus, or rewrites a linked watch workout.

If another tab saved first, copy your draft before selecting **Reload session**. If the other
tab deleted the visit, you can still copy your unsaved notes before returning to Journal.

## Features

### Player accounts
- **Owner:** existing sessions, goals, reminders and coach chats stay with `owner`. Use the existing
  application password; there is no public sign-up or first-user takeover. Sign in again after upgrading.
- **Invite:** open **More → My profile → Invite a player → Create invitation**. Give one player
  the site address and the 32-character code privately. It works once and expires after 24 hours.
  Never share the owner password.
- **Join:** on the sign-in page select **I have an invitation**. Enter the code, a username
  (3–32 characters) and a passphrase (15–128 characters). Confirm it and select **Create account**.
- **Set up:** choose your level, sessions per week and practice style. Tap **Use this drill** to
  accept the suggestion, pick another drill or write a personal goal. Select **Start practising**
  to see it on Today. Sign back in to finish an interrupted setup without another invitation.
- **Suggestions:** solo practice starts with serve targets, partner rallies with a crosscourt
  challenge, coached practice with feeds, and match play with a between-point reset. Level changes
  the challenge. For instance, beginners aim for the middle of the box; advanced players call
  wide or down the T. A profile change adapts the exercise, not your chosen goal or past check-ins.
  Completing or archiving a goal keeps its instructions available from Journal.
- **Return:** use your username and passphrase, not the invitation code. Edit your preferences or
  sign out under **My profile**. Editing your profile does not replace your goals.
- **Privacy:** journals, goals, check-ins, insights and coaching history are separate. The existing
  Android connector, wearable imports and diagnostics remain owner-only. Invites do not grant device access.

This is a private pilot. Use HTTPS outside loopback. There is no email sign-in or password recovery.
If the code expires before you create an account, request a new one from the owner. Never post a code in an issue.

### Today, Quick log and Journal
- **Today** (`/`): choosing a goal doesn't log a session. The card shows the last two check-ins
  in playing order and the latest non-empty note for that focus, each dated. **Last 7 days**
  covers today and the six preceding local dates.
- **Quick log** (`/?handler=QuickLog`): save minutes, optional session type and one goal check-in.
  **Didn't try it** keeps the session and reminder without rating the goal. **No goal today** logs just the session.
- **Journal** (`/History`): revisit notes or return to an active focus. The detailed log, goals, coach
  and insights are still available under **More** on mobile.

Sessions live in the server database, not in the browser. [Try the simulated return visit](SETUP.md#quick-check-without-a-database)
without waiting for another practice.

### 🎯 Goals Hub
- Create development goals with categories (Technique, Tactical, Mental, Fitness, Fundamentals)
- Track progress via emoji timeline (😤 Struggled → 😐 Okay → ✅ Clicked)
- Up to 5 active goals with distinct names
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

### 📋 Journal
- All sessions with ratings, energy, focus results
- Desktop table + mobile card views
- [Session corrections](#edit-a-session) and deletion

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
After the first log, expand **Training dashboard** on Today for recent sessions, goal check-ins,
streak and reported energy. **This Week** counts from Sunday, unlike the rolling **Last 7 days** card.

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

This is an **owner-only** integration, not part of joining or installing the website. For an
isolated test, follow [local setup](SETUP.md#local-setup) and set a separate test key before
starting the app. Never use the production key or enable the connector on staging.

```powershell
$env:Connector__ApiKey = Read-Host 'Private test connector key' -MaskInput
```

For a physical phone, use a reachable HTTPS service, not the computer's `localhost` address.
See `AndroidConnector\README.md` in the workspace for the Android build and Health Connect permissions.
For an existing production device, see [owner pairing](#owner-pairing).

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
saves both as `null`. Quick log saves a session type only when selected; its energy-before
choice does not invent a numeric energy level. The full web form starts with neither selected
and retains explicitly supplied values, including energy 5 (the existing Normal mapping).
Averages use only verified, non-null energy, with reported sample counts
in coaching context; empty averages display **Not reported**, charts use JSON `null` gaps,
and incomplete comparison windows do not produce an energy-trend claim.

Migration `20260910214431_SessionFeedbackProvenance` makes `Sessions.EnergyLevel` nullable and
adds per-field source metadata: NotReported (0), UserReported (1), Unverified (2).
`SessionType` already was nullable. Deploy this schema with the application (startup applies migrations).
**Historical raw values are never rewritten.** The candidate predicate
`ExternalWorkoutId IS NOT NULL AND EnergyLevel = 5 AND SessionType = 'Practice'` is not safe:
the manual create route can create linked sessions with genuine values. The editor does not
change energy, type or their provenance. Older unlinked quick logs are also indistinguishable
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

#### Automatic Android operational diagnostics

The Android video-analysis app can send bounded operational events to its **existing paired
server** without USB or adb. This endpoint does not accept videos, images, frames, source URIs,
notes, prompts, targets, exception messages, stack traces, or arbitrary log text. The server
validates the whole batch before authorizing and storing it; an unsafe field rejects the batch
rather than being retained or echoed in a log.

All three routes use the existing `X-Connector-Key` guard:

| Route | Result |
|---|---|
| `POST /api/connectors/diagnostics` | A committed receipt: `batchId`, `acceptedEvents`, `duplicate` |
| `GET /api/connectors/diagnostics?limit=20` | `{ "batches": [...] }`, newest first; summaries contain `batchId`, `receivedAt`, `eventCount` |
| `GET /api/connectors/diagnostics/{batchId}` | The stored, normalized envelope; HTTP 404 when absent or expired |

Every diagnostic API response is `Cache-Control: no-store`. The list defaults to 20;
values outside 1..20 or malformed IDs return HTTP 400. Example upload:

```json
{
  "schemaVersion": 1,
  "batchId": "11111111-2222-3333-4444-555555555555",
  "events": [{
    "version": 1,
    "at": "2026-09-15T05:20:00Z",
    "event": "video_frame_decode_failed",
    "fields": { "positionMs": 1234, "codecMime": "video/avc" },
    "causes": ["java.lang.IllegalStateException"]
  }]
}
```

Uploads may send `X-Client-Trace-Id: <batchId>` alongside the connector key. Only one canonical
lowercase UUID matching the validated envelope's `batchId` is logged for client correlation,
after authorization; missing headers remain supported. Invalid, multiple, or mismatched values
are ignored with the fixed `invalid_client_trace_id` warning, never echoed or stored. Diagnostic
API responses include `X-Trace-Id` containing the server's own trace identifier, including error
responses; a supplied trace header cannot replace it. Headers do not change payload idempotency.

The UTF-8 JSON body is limited to **64 KiB**, including unknown-length/chunked requests, and
must contain **1..100 events**. Each event requires `version`, an ISO-8601 `at` with a timezone,
an allowlisted `event`, a `fields` object of at most **32** keys (possibly empty), and a `causes`
array of **0..8** class identifiers (at most **160** characters each). Unknown or duplicated
root/event/field properties are rejected. Content encoding is not supported.

`Services/DiagnosticService.cs` defines the explicit event and field allowlists shared with
the Android analysis diagnostics policy. Numeric counters and sizes are integers in
`[-1, 9007199254740991]`; `disabled` is boolean. State, phase, mode, and classification fields
use fixed enums. `status` also accepts an integer; `statusCode` accepts uppercase letters and
underscores, while exit `reason` also allows digits, each at most 64 characters. `runId` and
`batchId` must be canonical lowercase UUIDs. MIME values are empty or `video/` followed by
1..80 ASCII letters, digits, `.`, `+`, or `-`. Version/device/model labels contain only ASCII
letters, digits, spaces, `.`, `_`, `+`, `(`, `)`, `-`, at most 120 characters. Exception classes
must use the approved Java, Android, Google, application, or Kotlin namespaces; `thread` and
free-form error text are not accepted.

HTTP **200 is sent only after commit**. Retrying the same ID with the same canonical payload
returns `duplicate: true`; different content returns **409** without overwriting the original.
Canonicalization removes whitespace and sorts object fields, but preserves event order, cause
order, and timestamp spelling. Invalid JSON or unsafe content returns **400**, oversized bodies
**413**, unsupported media/encoding **415**, invalid or absent keys **401**, and an unconfigured
connector **503**. Storage failure is not acknowledged as success. Receipt logs contain only
batch ID, count, duplicate status, and trace ID; rejection logs contain fixed codes and trace IDs.

Sign in as `owner` and open **More > Diagnostics** to browse the
latest 20 summaries and a selected batch. This Razor page requires login **even in Development**,
HTML-encodes payloads, and never puts the connector token in the page. A login cookie does not
authorize the connector API, and public health never exposes diagnostic data.

**Deployment and retention:** the additive `AddDiagnosticBatches` EF migration uses the existing
`TennisDbContext` PostgreSQL connection (`DATABASE_URL` on Render/Neon), never Render's ephemeral
disk. Startup applies it alongside the existing `SessionFeedbackProvenance` migration, unchanged.
There are no new required settings: `Connector:ApiKey` and `AppAuth:Password` retain their existing
roles. Retention constants are **seven days from server receipt** and **100 newest batches across
the owner's paired devices**, not per device: at most **6.25 MiB of canonical payload**, excluding
database/index/WAL/backup overhead. Insertion, duplicate detection, and pruning share a PostgreSQL
transaction/table lock so multiple server instances cannot race the cap. Identical retries do not
refresh the receipt time.

Expired batches are inaccessible and pruned on every diagnostic read/write. A startup and
15-minute background sweep also removes idle expired rows while the server is running; a sleeping
Render instance cannot run a sweep until it resumes. Existing database backups have their own
retention policy. Idempotency lasts only while a batch is retained: an ID retried after expiry or
count-based eviction can be accepted as new.

Run the loopback HTTP cases, with optional local PostgreSQL concurrency/migration coverage:

```powershell
dotnet test .\TennisIntelligence.Tests\TennisIntelligence.Tests.csproj --filter "FullyQualifiedName~DiagnosticEndpointTests"
```

The existing `TENNIS_TEST_POSTGRES` fixture is optional, accepts loopback hosts only, and creates
and deletes an isolated randomly named database. No production database is needed for these tests.
The server owns `TennisIntelligence.Tests\Fixtures\diagnostics-batch-v1.json`, a synthetic copy of
the Android wire fixture. Its compatibility test always runs, including standalone CI checkouts,
and uploads all four events through the real endpoint with trace correlation and an idempotent retry.
No sibling repository or checkout name is required; a missing server fixture fails the test.

When changing the wire fixture, update both copies and compare them before submitting. Set
`$androidRepo` to the Android checkout path (`AndroidConnector` or the local `AndroidAnalysis`):

```powershell
$androidRepo = '..\AndroidConnector'
$android = Get-Content (Join-Path $androidRepo 'app\src\test\resources\diagnostics-batch-v1.json') -Raw |
    ConvertFrom-Json | ConvertTo-Json -Depth 32 -Compress
$server = Get-Content '.\TennisIntelligence.Tests\Fixtures\diagnostics-batch-v1.json' -Raw |
    ConvertFrom-Json | ConvertTo-Json -Depth 32 -Compress
if ($android -cne $server) { throw 'Android and server diagnostic wire fixtures differ.' }
```

### Durable cloud database and backups

**Production only.** The site uses Neon PostgreSQL via `DATABASE_URL`. For the first backup on
Windows, install the PostgreSQL command-line tools and Node.js, authenticate the Neon CLI and
confirm the project, database and role in [the configuration script](scripts/Configure-NeonBackup.ps1).
It uses explicit defaults, not the project selected in a dashboard.

```powershell
.\scripts\Configure-NeonBackup.ps1
```

This stores the connection URL encrypted with Windows DPAPI for the current user, creates a
custom-format backup and schedules backups at 2 a.m. and sign-in. For a fresh pre-release dump
after configuration, run `.\scripts\Backup-Neon.ps1`. It retains the newest 30 dumps in
`OneDrive\TennisTrackerBackups` when OneDrive is available, otherwise `Documents\TennisTrackerBackups`.
Protect that folder: the dumps contain private journals and are not encrypted by the script.
Follow the [restore and cutover checklist](SETUP.md#production-is-manual) before upgrading.

### Owner pairing

**Not a local demo.** [Start-CloudPairing](scripts/Start-CloudPairing.ps1) opens a local page
but connects to the saved **live Neon database** and applies pending migrations on startup.
Only run it from the production revision, after the [account cutover](SETUP.md#production-is-manual).
It needs the owner's locally configured `AppAuth:Password`, the stored Windows connector key
and Neon connection, and a free port 5082.

```powershell
.\scripts\Start-CloudPairing.ps1
```

Sign in as `owner` locally and scan the QR code on **Imports** with the owner's phone.
The code contains the connector key. Don't share it or a screenshot. Stop the local server
and close the shell when done.

## Tech Stack

- **Backend**: ASP.NET Core 10 (Razor Pages)
- **Database**: PostgreSQL with EF Core 10 (Npgsql), managed via migrations
- **AI**: Ollama (local LLM) with rule-based fallback coach
- **UI**: Bootstrap 5, mobile-first responsive design
- **Authentication** — invite-only player cookies for web pages; owner device key for connector APIs

## Architecture

See [ARCHITECTURE.md](ARCHITECTURE.md) for detailed design decisions and data model documentation.

## Keeping the guides current

Update the affected guide in the same change as the feature:

- **Player experience:** keep the screen names, steps, expected result and limitations here.
- **Setup or deployment:** update [SETUP.md](SETUP.md) with prerequisites, commands, success checks
  and recovery steps. Document setting names, never credentials or personal data.
- **Code or data flow:** update [ARCHITECTURE.md](ARCHITECTURE.md) with the entry point, ownership
  rules and migration impact. Check links and walk through the changed instructions with sample data.

When handing off a release, distinguish **local**, **CI passed**, **staging** and **production**.
Record the revision actually observed in each environment and the next unblocked action.
