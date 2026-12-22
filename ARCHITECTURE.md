# Architecture — Tennis Intelligence

## Design Philosophy

The website is an invite-only ASP.NET Core Razor Pages application with PostgreSQL. The core
journey is **choose a focus → log a session → review your reminder**. It works without a
wearable, a language model or the separate desktop video tools.

## Developer map

Start with [a local walkthrough](SETUP.md#first-local-walkthrough). Follow the request from
the page handler to the service, then check the corresponding HTTP tests. Paths below are
relative to the website repository.

| Player action | Entry point | Where the behavior lives |
|---|---|---|
| Invite, join, sign in or edit a profile | [Invite](Pages/Invite.cshtml.cs), [Join](Pages/Join.cshtml.cs), [Login](Pages/Login.cshtml.cs), [Profile](Pages/Profile.cshtml.cs) | [PlayerAccountService](Services/PlayerAccountService.cs) and [PlayerAuthentication](Security/PlayerAuthentication.cs) |
| Pick a focus and return to it | [Today](Pages/_Today.cshtml) → [Index handlers](Pages/Index.cshtml.cs) | [PracticeService](Services/PracticeService.cs) selects the active goal and looks up its reminder |
| Plan the next visit or review the week | [Today](Pages/_Today.cshtml) and [dashboard](Pages/Index.cshtml) | `PracticeService.PlanWeek` derives both views from the same player-local session calendar |
| Suggest a first drill | [Profile](Pages/Profile.cshtml), Today and goal pages | [PracticeDrills](Services/PracticeDrills.cs) orders the choices by practice style and adjusts the exercise to the playing level |
| Record a practice | [Quick log](Pages/_QuickLog.cshtml) → `IndexModel.OnPostSaveQuickLogAsync` | `PracticeService.LogAsync` saves the receipt, visit, focus and events together |
| Review or add past sessions | [Journal](Pages/History.cshtml.cs), [Detailed log](Pages/LogSession.cshtml.cs) | [Session](Models/Session.cs), [DevelopmentGoal and GoalCheckIn](Models/DevelopmentGoal.cs) |
| Correct a visit | [Edit session](Pages/EditSession.cshtml.cs) | [SessionEditService](Services/SessionEditService.cs) checks the saved goal links and revision before changing the player's journal |
| Ask about a goal | [Goal detail](Pages/GoalDetail.cshtml) → [Coach](Pages/Coach.cshtml.cs) | [CoachService](Services/CoachService.cs) builds context. The URL contains a goal ID, not private goal text. |
| Sync the owner's device | [ConnectorEndpoints](Connectors/ConnectorEndpoints.cs) | [WearableImportService](Services/WearableImportService.cs) imports readings. [SessionLogService](Services/SessionLogService.cs) saves feedback separately. |

[PlayerAccountTests](TennisIntelligence.Tests/PlayerAccountTests.cs) covers two independent players,
their permissions and the owner migration. [CoachingTrustTests](TennisIntelligence.Tests/CoachingTrustTests.cs)
exercises the real forms, returning-player recap and unknown versus reported data. Both use the
[loopback test host](TennisIntelligence.Tests/ConnectorTestHost.cs), not the configured website database.
[EditSessionTests](TennisIntelligence.Tests/EditSessionTests.cs) covers stale forms, concurrent saves,
historical feedback and linked workouts through that host.
[QuickLogTests](TennisIntelligence.Tests/QuickLogTests.cs) covers simultaneous submissions,
lost confirmations, changed drafts and retries after deletion.

**Example:** A player selects *Second serve targets*, logs 30 minutes and leaves a note. `Session`
records the time; `GoalCheckIn` links the player's feeling and note to that goal. Today reads the
most recent non-empty note for the selected goal, even when a later attempt has no note. Switching
goals changes which reminder appears; it does not move or delete the original.

**Weekly plan:** `PlanWeek` counts sessions and minutes from local Sunday through today.
Each active goal's check-ins advance its exercise from the first drill to alternating repeats
and variations. The rolling seven-day calendar and last reminder can span the Sunday reset.

**Drill suggestions:** onboarding previews the same choices the server resolves on submission.
Only a matching name and original catalog description identify a built-in drill. The saved goal
stays unchanged when the profile changes. Closing an active drill saves its displayed goal
instructions for Journal. Personal goals retain their own text and general follow-ups.
With no profile, Today uses the original catalog order.

## Player boundary

`PlayerAuthentication` requires sign-in for journal pages in every environment. An owner invitation
lasts 24 hours; redemption deletes its digest and saves a player with an ASP.NET Core Identity
password hash in one transaction. The `owner` login uses the existing `AppAuth:Password` instead.
Level, sessions per week and practice style belong to the profile; initial focus is a development goal.

[PlayerScope](Security/PlayerScope.cs) binds the signed-in ID. [TennisDbContext](Data/TennisDbContext.cs)
filters journal rows and assigns `PlayerId` on insert. Composite foreign keys keep check-ins and
skipped goals within a journal. Only enrollment and sign-in look up accounts across identities.
Paired-device requests bind the original owner after connector authorization, never from a form
field or another player's cookie.

Imports, pairing, diagnostic records and the cached training report stay owner-only. An invitation
is not a connector key. Keep private pages and API responses out of the [service worker cache](wwwroot/sw.js).

## Data Model

### Core Entities

`PlayerId` is an EF Core shadow property on sessions, Quick log receipts, goals, check-ins, coach messages and
interaction logs. It is not a form field. [Accounts and invitations](Models/PlayerAccount.cs)
are separate: a pending invite has no access to a journal.

```
PlayerAccount
├── Id, Username, PasswordHash (null for owner)
└── Level, SessionsPerWeek, PracticeStyle

PlayerInvitation
└── Digest, ExpiresAt

QuickLogReceipt
└── PlayerId + Id (per form) → zero or one Session

DevelopmentGoal
├── Id, Name, Category, Description
├── Status (Active / Completed / Archived)
├── CreatedAt, CompletedAt, LastFocusedAt
└── CheckIns[] ──→ GoalCheckIn

GoalCheckIn
├── Id, GoalId, SessionId
├── HowItFelt (Struggled / Okay / Clicked)
└── Note (optional)

Session
├── Id, Date, DurationMinutes, SessionType, MatchFormat
├── SessionRating (1-5 emoji scale)
├── BodyFeel (Good / Okay / Sore) — v2 simplified body check
├── EnergyLevel, EnergyBefore, EnergyAfter
├── ElbowPain?, ShoulderTightness? — nullable legacy fields
├── BreakdownAreas, BreakdownReasons — legacy comma-separated
├── FocusArea, FocusAchieved — legacy focus tracking
├── OpponentLevel, PlayStyle, MentalState, MatchResult — match context
├── Notes, SkippedGoalId?, EditRevision, QuickLogId?
└── GoalCheckIns[] ──→ GoalCheckIn

InteractionLog
├── Id, PageName, Action, Metadata, Timestamp
└── (indexes on Timestamp and Action+Timestamp)

ImportBatch
├── Source, FileName, SchemaVersion
├── ExportedAt, ImportedAt, Status
└── Inserted, Updated, Unchanged, Rejected counts

ExternalWorkout
├── Source + SourceRecordId — unique source identity
├── Overlapping source aliases preserve the first stored identity
├── SourceApplication, ActivityType
├── StartedAt, EndedAt, SourceLastModifiedAt
├── Distance, calories, min/average/max heart rate
├── HeartRateSamples — detailed workout timeline
├── RawPayload — versioned source evidence
└── LastImportBatchId ──→ ImportBatch

ExternalDailySummary
├── Source + SummaryDate — unique daily identity
├── Steps, active/total calories, distance
├── Resting heart rate, HRV, oxygen saturation, VO2 max
├── Sleep duration and awake/light/deep/REM minutes
└── RawPayload + LastImportBatchId

ExternalBodyMeasurement
├── Source + SourceRecordId — unique source identity
├── MeasuredAt, WeightKg, BodyFatPercent
└── RawPayload + LastImportBatchId
```

### Key Relationships

- **Goal → CheckIns**: one-to-many, cascade delete
- **Session → GoalCheckIns**: one-to-many, cascade delete
- **GoalCheckIn**: unique constraint on (GoalId, SessionId) — one check-in per goal per session
- **Session deletion** cascades to remove associated goal check-ins (intentional: deleting evidence of play removes that data point)
- **Corrections** update only the existing session and its recorded goals. A single check-in can
  switch to a skip only if `Session.Notes` is free to hold its reminder. Correcting an older
  visit never changes `LastFocusedAt`, the recorded workout, energy or session type.
- **Practice focus**: Today uses the most recently selected active goal, falling back to the newest active one.
  A rating and its reminder belong to `GoalCheckIn`. An explicit skip uses `Session.SkippedGoalId` and
  `Session.Notes` instead, so goal statistics count only attempts.

### Design Decisions

**Why nullable pain fields?** The v2 pivot de-emphasizes body tracking. Making `ElbowPain` and `ShoulderTightness` nullable prevents new sessions (that skip the legacy body section) from producing fake "pain = 1" data that would mislead analytics and AI coaching.

**Why at most 5 active goals?** The detailed log shows every active goal. Limiting the list keeps it scannable on mobile.

**Why GoalCheckIn.SessionId is required (not nullable)?** A check-in represents work done on a goal during a specific session. Standalone reflections (outside sessions) are a different concept and would get a separate model if needed later.

**Why constrained string values instead of enums?** C# enums map to integers in PostgreSQL, which makes the database harder to read directly. String constants with static classes (e.g., `GoalCategories.Technique`, `GoalFeelings.Clicked`) keep the DB human-readable while preventing typo drift at compile time.

**Why keep wearable workouts separate from tennis sessions?** A tennis session is a subjective reflection, while an external workout is imported sensor evidence. Keeping them separate preserves provenance and allows a later linking workflow without making either record dependent on the other.

**Why retain the raw wearable payload?** Connector mappings will evolve as Samsung, Health Connect, and file formats change. Retaining the versioned source record allows corrected mappings and derived metrics to be rebuilt without re-exporting the original data.

**Why use Health Connect as the primary connector?** It provides one permission and schema layer across Samsung Health and other Android health sources. Schema version 2 preserves source identifiers, stores detailed workout heart-rate samples, and adds daily recovery/activity context. Source-aware upserts prevent repeated exports from duplicating records, while overlapping sessions from Samsung retain the existing stored identity.

**Why is Samsung Health Data SDK optional?** Samsung-only values such as Energy Score and sleep score require Samsung's authenticated SDK download and developer mode for a personal debug build. The AAR is not stored in this repository; it must be downloaded under the user's Samsung Developer account and its SDK terms.

## Service Architecture

```
Pages (Razor Pages)
  ├── Login, Join, Profile, Invite (sign-in, setup and owner invitations)
  ├── Index (Today, quick log and dashboard)
  ├── LogSession (Session + Goal check-in logging)
  ├── Goals (Goals Hub — create, complete, archive)
  ├── GoalDetail (Per-goal timeline and history)
  ├── History, EditSession (Journal and corrections)
  ├── Insights (Session and training summaries under More)
  └── Coach (AI chat interface)

Services
  ├── PlayerAccountService — enrollment, authentication and practice preferences
  ├── PracticeService — focus selection, weekly plan, reminders, session calendar and quick check-ins
  ├── SessionEditService — correct or delete visits without overwriting a newer edit
  ├── CoachService — orchestrates AI coaching
  │   ├── BuildContextAsync() — builds SessionContext with goals + usage data
  │   ├── OllamaCoachProvider — LLM-based coaching (llama3.2)
  │   └── RuleBasedCoachProvider — pattern-based fallback
  ├── ActivityGuidanceService — compares recent steps with the earlier activity baseline
  └── InteractionService — tracks app usage for feedback loop

Filters
  └── InteractionLoggingFilter — global IAsyncPageFilter for automatic page view logging

Data
  └── TennisDbContext — EF Core context with all entities, managed via migrations
```

### AI Coach Flow

1. A player asks a question on the Coach page.
2. `CoachService.AskCoachAsync()` builds a `SessionContext` from up to 100 recent sessions.
   Without sessions, it returns only available wearable context. Otherwise it includes:
   - Session history and aggregate stats
   - Active development goals with check-in summaries
   - Recently completed goals
   - App usage patterns (interaction data)
3. The context is passed to the active provider (Ollama → RuleBased fallback)
4. Ollama builds a system prompt with all context sections; RuleBased uses pattern matching

Neither path reads video clips. A check-in is a player's impression, not proof of technical improvement.

### Interaction Tracking

The interaction loop tracks **actionable signals**, not full analytics:

- **Automatic**: Page views via global filter (maps routes to page name constants)
- **Manual**: Semantic actions logged in page handlers (SessionLogged, GoalCreated, CoachAsked, etc.)
- **Consumption**: `InteractionService.GetUsageSummaryAsync()` computes ~10 usage signals
- **Delivery**: Usage data is included in the AI Coach's context for engagement nudges

Action and page name constants live in `Models/InteractionLog.cs` to prevent string drift.

## Migration Strategy

[PracticeFocus](Migrations/20261220150452_PracticeFocus.cs) adds `LastFocusedAt` and `SkippedGoalId`.
Downgrade refuses to discard either value. [PlayerAccounts](Migrations/20261221065034_PlayerAccounts.cs)
assigns existing sessions, goals, check-ins, coach messages and interaction logs to the reserved
owner. Its temporary backfill default is removed before new writes.
Downgrade refuses to merge private journals or discard accounts, preferences or invitations.
Old builds don't filter by player. [Stop every old instance](SETUP.md#production-is-manual),
including local pairing servers, before the first production migration.

[SessionEditRevision](Migrations/20261222104905_SessionEditRevision.cs) starts existing entries
at revision zero. Edits and deletes lock the player's session before touching its check-ins.
EF checks the revision on both paths. Each correction, even to a check-in alone, advances it
in the same save as the `SessionEdited` event. A stale edit gets HTTP 409; a stale delete
returns to Journal with a warning. Downgrade refuses to discard nonzero revisions.

[QuickLogReceipts](Migrations/20261222181717_QuickLogReceipts.cs) keys each form by player and
a random ID. A concurrent insert loses at the receipt key; its whole save rolls back. An unchanged
retry gets the original acknowledgement, not a second check-in or debrief. Changed or deleted
visits return 409. Deletion retains only the two IDs, not a copy of the note. Downgrade refuses
to discard receipts. Existing and non-Quick-log visits have no receipt.

The [browser](wwwroot/js/quick-log.js) keeps the draft in the tab until the response confirms
that form ID. The first tap fixes the local practice date. Without JavaScript the form uses
the day it opened and a normal redirect. New writes accept today or yesterday; a previously
saved receipt can still be confirmed later.

`POST /practice/SaveQuickLog` uses a [dedicated route](Security/PlayerAuthentication.cs)
so older binaries cannot mistake a retry for a new visit. The old POST only recovers the draft.
Both paths require sign-in and antiforgery. No private draft enters the service worker cache.

- EF Core migrations use `dotnet ef` matching the project's EF Core version.
- `Database.Migrate()` runs on startup — auto-applies pending migrations
- Fresh databases get the full schema from the migration chain
- Schema evolution: new columns are nullable or have safe defaults to preserve existing data

## Delivery

The [release workflow](.github/workflows/release.yml) runs [Test-Release](scripts/Test-Release.ps1)
in CI. Only the configured staging branch can call [Deploy-Staging](scripts/Deploy-Staging.ps1).
[Program.cs](Program.cs) checks staging configuration before applying migrations and exposes the
running revision at `/api/health`. [Test-Deployment](scripts/Test-Deployment.ps1) checks that
revision and the journal login redirect. Production promotion is [manual](SETUP.md#production-is-manual).

## File Organization

```
TennisIntelligence/
├── .github/workflows/ — CI and staging
├── Data/           — DbContext
├── Filters/        — Global Razor Page filters
├── Migrations/     — EF Core migrations
├── Models/         — Entity models + string constants
├── Pages/          — Razor Pages (.cshtml + .cshtml.cs)
│   └── Shared/     — Layout template
├── Security/       — Browser authentication and player scope
├── Services/       — Business logic + AI coaching
├── scripts/        — Release checks, deployment, backup and pairing utilities
├── TennisIntelligence.Tests/ — Unit and loopback HTTP tests
├── wwwroot/        — Static assets (CSS, JS, Bootstrap)
├── Program.cs      — DI registration + middleware pipeline
└── appsettings.json — Configuration (DB connection, Ollama settings)
```
