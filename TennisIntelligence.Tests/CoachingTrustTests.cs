using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Verifies coaching evidence through real saves, page rendering and coach orchestration.</summary>
public sealed class CoachingTrustTests
{
    /// <summary>Verifies no sessions produces unknown energy in the actual outgoing prompt.</summary>
    [Fact]
    public async Task EmptyHistory_DoesNotInventEnergy()
    {
        var ollama = new RecordingOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);

        Assert.Equal("Synthetic coaching response.", await AskAsync(host, "summary"));
        Assert.Contains("Total sessions logged: 0", ollama.Prompt);
        Assert.Contains("Energy level: not reported", ollama.Prompt);
        Assert.DoesNotContain("0.0/10", ollama.Prompt);
        foreach (var route in new[] { "/", "/Insights", "/History" })
        {
            var html = await host.Client.GetStringAsync(route);
            Assert.DoesNotContain("Energy holding steady", html);
            Assert.DoesNotContain("Energy trending", html);
        }
    }

    /// <summary>Verifies unreported phone values stay absent in prompts, fallback text, pages and chart JSON.</summary>
    [Fact]
    public async Task PhoneOnlyHistory_ExcludesUnknownsEverywhere()
    {
        var ollama = new UnavailableOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        await host.SeedAsync(Enumerable.Range(1, 5).Select(id => ConnectorTestHost.Workout(id, id)).ToArray());
        foreach (var id in Enumerable.Range(1, 5))
            await SavePhoneAsync(host, id);

        var answer = await AskAsync(host, "session summary");
        Assert.Contains("Energy: **not reported**", answer);
        Assert.DoesNotContain("Energy levels look healthy", answer);
        Assert.DoesNotContain("0.0/10", answer);
        Assert.Contains("Energy level: not reported", ollama.Prompt);
        Assert.Contains("Session type not reported", ollama.Prompt);
        Assert.DoesNotContain("Energy 5/10", ollama.Prompt);
        Assert.DoesNotContain("Practice", ollama.Prompt);

        var home = await host.Client.GetStringAsync("/");
        Assert.Contains("Energy not reported", home);
        Assert.DoesNotContain("Energy holding steady", home);
        using var chart = ReadEnergyChart(home);
        Assert.Equal(5, chart.RootElement.GetArrayLength());
        Assert.All(chart.RootElement.EnumerateArray(), value => Assert.Equal(JsonValueKind.Null, value.ValueKind));

        var history = await host.Client.GetStringAsync("/History");
        var insights = await host.Client.GetStringAsync("/Insights");
        Assert.Contains("Not reported", history);
        Assert.Contains("Not reported", insights);
        Assert.DoesNotContain("5/10", history);
        Assert.DoesNotContain("0/10", history);
        Assert.DoesNotContain(">Practice<", history);
        Assert.DoesNotContain(">Practice<", insights);
        Assert.DoesNotContain("higher reported energy", insights);
    }

    /// <summary>Verifies genuine manual five and nine survive mixed-history aggregation and rendering.</summary>
    [Fact]
    public async Task MixedHistory_PreservesManualEnergyAndType()
    {
        var ollama = new RecordingOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        await SavePhoneAsync(host, 1);
        await SaveManualAsync(host, new()
        {
            ["Session.EnergyLevel"] = "5", ["Session.EnergyBefore"] = "Normal",
            ["Session.SessionType"] = "Practice"
        });
        await SaveManualAsync(host, new()
        {
            ["Session.Date"] = "2026-09-09", ["Session.EnergyLevel"] = "9",
            ["Session.SessionType"] = "Match"
        });

        await AskAsync(host, "session summary");
        Assert.Contains("Average reported energy level: 7.0/10 across 2 reported session(s)", ollama.Prompt);
        Assert.Contains("Energy 5/10", ollama.Prompt);
        Assert.Contains("Energy 9/10", ollama.Prompt);
        Assert.Contains("Session type not reported", ollama.Prompt);
        Assert.Contains("Practice", ollama.Prompt);
        Assert.Contains("Match", ollama.Prompt);

        using var scope = host.Services.CreateScope();
        var sessions = await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync();
        Assert.Contains(sessions, s => s.ExternalWorkoutId == 1 && s.EnergyLevel is null && s.SessionType is null);
        Assert.Contains(sessions, s => s.ExternalWorkoutId is null && s.EnergyLevel == 5 && s.SessionType == "Practice");
        Assert.Contains(sessions, s => s.EnergyLevel == 9 && s.SessionType == "Match");

        var home = await host.Client.GetStringAsync("/");
        using var chart = ReadEnergyChart(home);
        Assert.Contains(chart.RootElement.EnumerateArray(), v => v.ValueKind == JsonValueKind.Null);
        Assert.Contains(chart.RootElement.EnumerateArray(), v => v.ValueKind == JsonValueKind.Number && v.GetInt32() == 5);
        Assert.Contains(chart.RootElement.EnumerateArray(), v => v.ValueKind == JsonValueKind.Number && v.GetInt32() == 9);
        Assert.Contains(">7</div>", home);
        Assert.DoesNotContain("Energy holding steady", home);
        var insights = await host.Client.GetStringAsync("/Insights");
        Assert.Contains(">7.0</h3>", insights);
        Assert.Contains(">7.0</td>", insights);
        var history = await host.Client.GetStringAsync("/History");
        Assert.Contains("5/10", history);
        Assert.Contains(">Practice</span>", history);
    }

    /// <summary>Verifies omitted web fields and quick-log feedback are not supplied by model defaults.</summary>
    [Fact]
    public async Task WebForms_OmittedFieldsRemainUnknown()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        var form = await host.Client.GetStringAsync("/LogSession");
        Assert.Contains("id=\"energyLevelInput\" value=\"\"", form);
        Assert.DoesNotMatch("name=\"Session.SessionType\"[^>]*checked", form);
        Assert.DoesNotMatch("name=\"Session.EnergyBefore\"[^>]*checked", form);
        await SaveManualAsync(host, new());
        var quickForm = await host.Client.GetStringAsync("/?handler=QuickLog");
        Assert.DoesNotMatch("name=\"QuickEnergyBefore\"[^>]*checked", quickForm);
        await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickDuration"] = "45",
            ["QuickRating"] = "4"
        });
        await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickDuration"] = "30",
            ["QuickRating"] = "4",
            ["QuickEnergyBefore"] = "Normal"
        });

        using var scope = host.Services.CreateScope();
        var sessions = await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync();
        Assert.Equal(3, sessions.Count);
        Assert.All(sessions, session =>
        {
            Assert.Null(session.EnergyLevel);
            Assert.Null(session.SessionType);
        });
        Assert.Contains(sessions, s => s.DurationMinutes == 45 && s.EnergyBefore is null);
        Assert.Contains(sessions, s => s.DurationMinutes == 30 && s.EnergyBefore == "Normal");
    }

    /// <summary>Verifies one drill survives repeat selection and its note follows only that goal.</summary>
    [Fact]
    public async Task QuickLog_DrillCheckInCarriesIntoTodayAndJournal()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        await host.Client.GetStringAsync("/");
        Assert.Empty(await db.DevelopmentGoals.ToListAsync());

        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "rally" });
        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "rally" });
        var goal = await db.DevelopmentGoals.SingleAsync();
        Assert.Empty(await db.Sessions.ToListAsync());
        var quick = await host.Client.GetStringAsync("/?handler=QuickLog");
        Assert.Matches($"<option(?=[^>]*selected)(?=[^>]*value=\"{goal.Id}\")[^>]*>", quick);

        await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = "Clicked",
            ["QuickSessionType"] = "Drill",
            ["QuickDuration"] = "45",
            ["QuickNote"] = "  Pick a target <early>  "
        });

        var session = await db.Sessions.AsNoTracking().Include(s => s.GoalCheckIns).SingleAsync();
        Assert.Equal("Drill", session.ReportedSessionType);
        Assert.Equal(45, session.DurationMinutes);
        Assert.Null(session.FocusAchieved);
        var check = Assert.Single(session.GoalCheckIns);
        Assert.Equal(goal.Id, check.GoalId);
        Assert.Equal(GoalFeelings.Clicked, check.HowItFelt);
        Assert.Equal("Pick a target <early>", check.Note);
        foreach (var route in new[] { "/", "/History", $"/GoalDetail/{goal.Id}" })
            Assert.Contains("Pick a target &lt;early&gt;", await host.Client.GetStringAsync(route));

        var next = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickDuration"] = "30",
            ["QuickFeeling"] = "Okay"
        });
        Assert.Contains("Pick a target &lt;early&gt;", next);
        var changed = await PostFormAsync(host, "/", "/?handler=Focus", new() { ["Cue"] = "Watch the toss" });
        Assert.Contains("id=\"focusName\">Watch the toss", changed);
        Assert.DoesNotContain("Pick a target", changed);
        Assert.DoesNotContain("How this focus felt", changed);
        Assert.Contains("Pick a target &lt;early&gt;", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies a returning player sees the last two attempts in playing order, not entry order.</summary>
    [Fact]
    public async Task Today_ReturnVisitShowsTwoAttemptsAndTheMatchingReminder()
    {
        var clock = new ConnectorTestHost.TestClock();
        await using var host = await ConnectorTestHost.StartWebAsync(timeProvider: clock);
        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goalId = (await db.DevelopmentGoals.SingleAsync()).Id.ToString();
        await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goalId,
            ["QuickDuration"] = "45",
            ["QuickFeeling"] = "Struggled",
            ["QuickNote"] = "Pick a bigger target"
        });

        clock.UtcNow = clock.UtcNow.AddDays(3);
        using var returning = new HttpClient { BaseAddress = host.Client.BaseAddress };
        await ConnectorTestHost.SignInOwnerAsync(returning);
        var before = await returning.GetStringAsync("/");
        Assert.Contains("Second serve targets", before);
        Assert.Contains("Pick a bigger target", before);
        Assert.Contains("datetime=\"2026-09-11\"", before);
        Assert.DoesNotContain("datetime=\"2026-09-14\"", before);

        await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goalId,
            ["QuickDuration"] = "30",
            ["QuickFeeling"] = "Okay",
            ["QuickNote"] = "Use the same target on both sides"
        });
        await SaveManualAsync(host, new()
        {
            ["Session.Date"] = "2026-09-09",
            ["GoalCheckIns[0].GoalId"] = goalId,
            ["GoalCheckIns[0].WorkedOnIt"] = "true",
            ["GoalCheckIns[0].HowItFelt"] = "Clicked",
            ["GoalCheckIns[0].Note"] = "Earlier drill"
        });

        var after = await returning.GetStringAsync("/");
        Assert.Contains("Use the same target on both sides", after);
        Assert.DoesNotContain("Earlier drill", after);
        Assert.DoesNotContain("datetime=\"2026-09-09\"", after);
        Assert.Matches(@"(?s)datetime=""2026-09-11"".*?>Struggled<.*?datetime=""2026-09-14"".*?>Okay<", after);
        Assert.Contains("Earlier drill", await returning.GetStringAsync("/History"));
    }

    /// <summary>Verifies a skipped goal retains its reminder without affecting check-in counts.</summary>
    [Fact]
    public async Task QuickLog_SkippingDoesNotRateTheGoal()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["Cue"] = "One breath" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.SingleAsync();
        var today = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = "Skipped",
            ["QuickNote"] = "Try it in the warm-up",
            ["QuickDuration"] = "30"
        });
        var session = await db.Sessions.SingleAsync();
        Assert.Equal(goal.Id, session.SkippedGoalId);
        Assert.Null(session.FocusAchieved);
        Assert.Empty(await db.GoalCheckIns.ToListAsync());
        Assert.Contains("Try it in the warm-up", today);
        Assert.DoesNotContain("How this focus felt", today);
        Assert.Contains("Not practised", await host.Client.GetStringAsync("/History"));

        await PostFormAsync(host, "/History", $"/History?handler=Delete&id={session.Id}", new());
        Assert.DoesNotContain("Try it in the warm-up", await host.Client.GetStringAsync("/"));
    }

    /// <summary>Verifies skips count as visits, not drill attempts, and deletion updates the plan.</summary>
    [Fact]
    public async Task Today_WeeklyPlanSeparatesVisitsFromAttempts()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        Assert.DoesNotContain("Weekly goal:", await host.Client.GetStringAsync("/"));
        await PostFormAsync(host, "/Profile", "/Profile", new()
        {
            ["Preferences.Level"] = "Beginner",
            ["Preferences.SessionsPerWeek"] = "2",
            ["Preferences.PracticeStyle"] = "Solo drills"
        });
        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.SingleAsync();
        var skipped = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = "Skipped",
            ["QuickNote"] = "Bring a ball basket",
            ["QuickDuration"] = "45"
        });
        Assert.Contains("1 of 2 sessions", skipped);
        Assert.Contains("Hit five second serves from each side", skipped);
        Assert.Contains("Aim for the middle of the service box", skipped);
        Assert.DoesNotContain("Repeat the ten serves to the middle", skipped);
        Assert.Contains("Bring a ball basket", skipped);

        var recap = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new() { ["QuickDuration"] = "30" });
        Assert.Contains("Target met", recap);
        Assert.Contains("No check-ins on this focus", recap);
        var unlinked = await db.Sessions.SingleAsync(s => s.DurationMinutes == 30);
        await PostFormAsync(host, "/History", $"/History?handler=Delete&id={unlinked.Id}", new());
        var corrected = await host.Client.GetStringAsync("/");
        Assert.Contains("1 of 2 sessions", corrected);
        Assert.DoesNotContain("Target met", corrected);
    }

    /// <summary>Verifies calendar weeks use local play dates and exclude future or prior-week entries.</summary>
    [Fact]
    public async Task Today_WeeklyPlanRollsOverAtLocalSunday()
    {
        var clock = new ConnectorTestHost.TestClock { UtcNow = new DateTimeOffset(2026, 9, 13, 6, 30, 0, TimeSpan.Zero) };
        await using var host = await ConnectorTestHost.StartWebAsync(timeProvider: clock);
        host.Client.DefaultRequestHeaders.Add("Cookie", "TennisTimeZone=America%2FLos_Angeles");
        await PostFormAsync(host, "/Profile", "/Profile", new()
        {
            ["Preferences.Level"] = "Intermediate",
            ["Preferences.SessionsPerWeek"] = "3",
            ["Preferences.PracticeStyle"] = "Partner rallies"
        });
        foreach (var date in new[] { "2026-09-12", "2026-09-13", "2026-09-05", "2026-09-06" })
            await SaveManualAsync(host, new() { ["Session.Date"] = date });

        var saturday = await host.Client.GetStringAsync("/");
        Assert.Contains("2 of 3 sessions", saturday);
        Assert.DoesNotContain("Target met", saturday);
        clock.UtcNow = clock.UtcNow.AddHours(1);
        Assert.Contains("1 of 3 sessions", await host.Client.GetStringAsync("/"));
    }

    /// <summary>Verifies a stale or invalid check-in keeps the draft and never saves a partial session.</summary>
    [Theory]
    [InlineData("Archived", "Okay", "Practice")]
    [InlineData("Active", "Excellent", "Practice")]
    [InlineData("Active", "Okay", "Unknown")]
    public async Task QuickLog_InvalidCheckInPreservesDraft(string status, string feeling, string type)
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = new DevelopmentGoal { Name = "Recovery", Status = status, CreatedAt = ConnectorTestHost.Now.UtcDateTime };
        db.DevelopmentGoals.Add(goal);
        await db.SaveChangesAsync();
        var response = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = feeling,
            ["QuickDuration"] = "35",
            ["QuickSessionType"] = type,
            ["QuickNote"] = "Keep this draft"
        });
        Assert.Contains("validation-summary-errors", response);
        Assert.Contains("Keep this draft", response);
        Assert.Empty(await db.Sessions.ToListAsync());
        Assert.Empty(await db.GoalCheckIns.ToListAsync());
    }

    /// <summary>Verifies the rolling week includes the player's today and six prior calendar days only.</summary>
    [Fact]
    public async Task Today_RollingWeekUsesThePlayerDate()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        host.Client.DefaultRequestHeaders.Add("Cookie", "TennisTimeZone=America%2FLos_Angeles");
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var today = ConnectorTestHost.Now.AddDays(-1).UtcDateTime.Date;
        foreach (var day in new[] { -7, -6, 1 })
        {
            db.Sessions.Add(new Session
            {
                Date = today.AddDays(day),
                CreatedAt = ConnectorTestHost.Now.UtcDateTime,
                DurationMinutes = 30
            });
        }
        await db.SaveChangesAsync();

        var home = await PostFormAsync(host, "/?handler=QuickLog", ConnectorTestHost.QuickLogPost, new()
        {
            ["QuickDuration"] = "45"
        });
        Assert.Contains("2 sessions &middot; 75 min on court", home);
        Assert.Equal(today, (await db.Sessions.SingleAsync(s => s.DurationMinutes == 45)).Date);
    }

    /// <summary>Verifies a phone workout crosses midnight locally without moving a manual journal date.</summary>
    [Fact]
    public async Task Today_WorkoutUsesLocalDayAndPreservesManualDate()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        host.Client.DefaultRequestHeaders.Add("Cookie", "TennisTimeZone=Asia%2FKolkata");
        await host.SeedAsync(ConnectorTestHost.Workout(1, 6), ConnectorTestHost.Workout(2, 4));
        await SavePhoneAsync(host, 1);
        await SaveManualAsync(host, new()
        {
            ["Session.Date"] = "2026-09-03",
            ["Session.ExternalWorkoutId"] = "2"
        });

        var home = await host.Client.GetStringAsync("/");
        var journal = await host.Client.GetStringAsync("/History");
        Assert.Contains("1 session &middot; 60 min on court", home);
        Assert.Contains("Sep 05, 2026", journal);
        Assert.Contains("Sep 03, 2026", journal);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var phone = await db.Sessions.SingleAsync(s => s.ExternalWorkoutId == 1);
        Assert.Equal(ConnectorTestHost.Now.AddDays(-7).UtcDateTime.Date, phone.Date);
    }

    /// <summary>Verifies concurrent focus submissions share the last goal slot without splitting its history.</summary>
    [PostgresFact]
    public async Task Today_ConcurrentDrillSelectionsUseOneActiveGoal()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        foreach (var id in Enumerable.Range(1, 4))
        {
            db.DevelopmentGoals.Add(new DevelopmentGoal
            {
                Name = $"Goal {id}",
                CreatedAt = ConnectorTestHost.Now.AddDays(-id).UtcDateTime
            });
        }
        await db.SaveChangesAsync();
        await host.Client.GetStringAsync("/");

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "serve" })));
        var full = await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "rally" });

        Assert.Contains("Complete or archive", full);
        var active = await db.DevelopmentGoals.AsNoTracking().Where(g => g.Status == GoalStatuses.Active).ToListAsync();
        Assert.Equal(5, active.Count);
        Assert.Single(active, g => g.Name == "Second serve targets");
    }

    /// <summary>Verifies a legitimate zero is reported, rather than confused with an unknown value.</summary>
    [Fact]
    public async Task ManualZero_RemainsReported()
    {
        var ollama = new RecordingOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        await SaveManualAsync(host, new() { ["Session.EnergyLevel"] = "0" });
        await AskAsync(host, "summary");
        Assert.Contains("Average reported energy level: 0.0/10 across 1 reported session(s)", ollama.Prompt);
        Assert.Contains("0/10", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies form validation preserves supplied fields rather than resetting them to defaults.</summary>
    [Fact]
    public async Task InvalidManualSession_PreservesSelectionsWithoutSaving()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        var html = await SaveManualAsync(host, new()
        {
            ["Session.DurationMinutes"] = "0", ["Session.EnergyLevel"] = "8",
            ["Session.EnergyBefore"] = "Fresh", ["Session.SessionType"] = "Match"
        });
        Assert.Contains("id=\"energyLevelInput\" value=\"8\"", html);
        Assert.Matches("name=\"Session.SessionType\"[^>]*value=\"Match\"[^>]*checked", html);
        using var scope = host.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync());
    }

    /// <summary>Verifies the coach describes real analysed traces without inventing causes or prescribing harder work.</summary>
    [Theory]
    [InlineData("drift", "median heart-rate change")]
    [InlineData("steady", "does not establish whether fitness or technique")]
    [InlineData("falling", "does not establish whether fitness or technique")]
    [InlineData("light", "Less than 15%")]
    [InlineData("recent", "past 48 hours")]
    [InlineData("repeated", "At least three analysed")]
    [InlineData("missing", "not enough analysed tennis")]
    public async Task WearableNextSession_UsesMeasurementsNotCausalClaims(string scenario, string expected)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var workout = AnalysedFixture(1, scenario);
        await host.SeedAsync(scenario == "repeated"
            ? [workout, AnalysedFixture(2, scenario), AnalysedFixture(3, scenario)]
            : [workout]);

        var answer = await AskAsync(host, "What should I do next session?");
        Assert.Contains(expected, answer, StringComparison.OrdinalIgnoreCase);
        AssertNoUnsupportedClaims(answer);
        if (scenario == "drift")
        {
            Assert.Contains("+10 bpm", answer);
            Assert.Contains("effort and accuracy", answer);
        }
        var load = await host.Client.GetFromJsonAsync<ConnectorTrainingLoadResponse>("/api/connectors/training-load");
        Assert.NotNull(load);
        AssertNoUnsupportedClaims(string.Join(" ", load.Lines));
    }

    /// <summary>Verifies manual feedback does not re-enable unsupported wearable next-session advice.</summary>
    [Fact]
    public async Task MixedWearableHistory_UsesSafeAdviceInBothProviders()
    {
        var ollama = new UnavailableOllama();
        await using var host = await ConnectorTestHost.StartAsync(ollamaHandler: ollama);
        await host.SeedAsync(AnalysedFixture(1, "drift"));
        await SavePhoneAsync(host, 1);
        var answer = await AskAsync(host, "What should I do next session?");
        Assert.Contains("median heart-rate change", answer);
        AssertNoUnsupportedClaims(answer);
        Assert.Contains("Do not prescribe harder or longer work from heart rate alone", ollama.Prompt);
        Assert.Contains("Late-session drift: +10 bpm", ollama.Prompt);
        AssertNoUnsupportedClaims(ollama.Prompt);
    }

    /// <summary>Verifies pain takes priority over requests for exercises, even without pain measurements.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    [InlineData(7)]
    public async Task PainAdvice_DoesNotDiagnoseOrClearPlay(int? pain)
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        await host.SeedAsync(AnalysedFixture(1, "drift"));
        if (pain.HasValue)
            await SaveManualAsync(host, new() { ["Session.ElbowPain"] = pain.Value.ToString() });

        var answer = await AskAsync(host, "My elbow hurts: exercises for pain next session?");
        Assert.Contains("Do not push through pain", answer);
        Assert.Contains("qualified medical advice", answer);
        Assert.DoesNotContain("Drill Suggestions", answer);
        AssertNoUnsupportedClaims(answer);
        if (pain.HasValue) Assert.Contains($"**{pain:F1}/10**", answer);
        else Assert.Contains("No pain or tightness data", answer);
    }

    /// <summary>Verifies cancellation reaches the caller through the production coach entry point.</summary>
    [Fact]
    public async Task Coach_Canceled_PropagatesCancellation()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var scope = host.Services.CreateScope();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scope.ServiceProvider.GetRequiredService<CoachService>().AskCoachAsync("summary", cancellation.Token));
    }

    /// <summary>Verifies ambiguous raw history remains visible but never becomes trusted coaching evidence.</summary>
    [Fact]
    public async Task UnverifiedHistory_IsExcludedFromCoachingAndLabelledInPages()
    {
        var ollama = new UnavailableOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = new DevelopmentGoal
        {
            Name = "Synthetic target drill", CreatedAt = ConnectorTestHost.Now.UtcDateTime
        };
        db.Sessions.Add(new Session
        {
            Date = ConnectorTestHost.Now.UtcDateTime.Date, CreatedAt = ConnectorTestHost.Now.UtcDateTime,
            DurationMinutes = 60, SessionRating = 4, EnergyLevel = 5, SessionType = "Practice",
            EnergyLevelSource = SessionValueSource.Unverified, SessionTypeSource = SessionValueSource.Unverified,
            GoalCheckIns = [new GoalCheckIn { Goal = goal, HowItFelt = GoalFeelings.Okay }]
        });
        await db.SaveChangesAsync();

        var answer = await AskAsync(host, "session summary");
        Assert.Contains("Energy: **no verified reports**", answer);
        Assert.Contains("Energy level: no verified reports", ollama.Prompt);
        Assert.Contains("1 unverified historical energy value(s) excluded", answer);
        Assert.Contains("1 unverified historical session type(s) excluded", answer);
        Assert.Contains("Energy unverified (excluded)", ollama.Prompt);
        Assert.Contains("Session type unverified (excluded)", ollama.Prompt);
        Assert.DoesNotContain("Energy 5/10", ollama.Prompt);
        Assert.DoesNotContain(", Practice", ollama.Prompt);
        using var chart = ReadEnergyChart(await host.Client.GetStringAsync("/"));
        Assert.All(chart.RootElement.EnumerateArray(), v => Assert.Equal(JsonValueKind.Null, v.ValueKind));
        foreach (var route in new[] { "/History", "/Insights" })
        {
            var html = await host.Client.GetStringAsync(route);
            Assert.Contains("Unverified (5/10)", html);
            Assert.Contains("Practice (unverified)", html);
            Assert.DoesNotContain(">Practice</", html);
        }
        var goalDetails = await host.Client.GetStringAsync($"/GoalDetail/{goal.Id}");
        Assert.Contains("Practice (unverified)", goalDetails);
        Assert.DoesNotContain(">Practice</", goalDetails);
    }

    /// <summary>Verifies a manual linked five is trusted without using the workout link as provenance.</summary>
    [Fact]
    public async Task ManualLinkedValue_IsReportedByTheWritePath()
    {
        var ollama = new RecordingOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        await SaveManualAsync(host, new()
        {
            ["Session.ExternalWorkoutId"] = "1", ["Session.EnergyLevel"] = "5",
            ["Session.SessionType"] = "Practice",
            ["Session.EnergyLevelSource"] = "Unverified", ["Session.SessionTypeSource"] = "Unverified"
        });
        using var scope = host.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.SingleAsync();
        Assert.Equal(1, session.ExternalWorkoutId);
        Assert.Equal(SessionValueSource.UserReported, session.EnergyLevelSource);
        Assert.Equal(SessionValueSource.UserReported, session.SessionTypeSource);
        await AskAsync(host, "summary");
        Assert.Contains("Average reported energy level: 5.0/10 across 1 reported session(s)", ollama.Prompt);
        Assert.DoesNotContain("unverified (excluded)", ollama.Prompt);
    }

    /// <summary>Verifies migration classifies ambiguous fields independently without changing stored values.</summary>
    [PostgresFact]
    public async Task Migration_PreservesHistoricalValuesAndRejectsLossyRollback()
    {
        const string previousMigration = "20260822220020_AddCoachChatHistory";
        var ollama = new RecordingOllama();
        await using var host = await ConnectorTestHost.StartWebAsync(ollamaHandler: ollama);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previousMigration);
        await host.SeedAsync(ConnectorTestHost.Workout(1), ConnectorTestHost.Workout(2));

        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Sessions" ("Date", "CreatedAt", "DurationMinutes", "EnergyLevel", "SessionType",
                "ExternalWorkoutId", "BreakdownAreas", "BreakdownReasons", "SessionRating")
            VALUES
                ('2026-09-10T00:00:00Z', '2026-09-10T00:00:00Z', 60, 5, 'Practice', 1, '', '', 4),
                ('2026-09-09T00:00:00Z', '2026-09-09T00:00:00Z', 60, 5, 'Match', NULL, '', '', 4),
                ('2026-09-08T00:00:00Z', '2026-09-08T00:00:00Z', 60, 8, 'Practice', NULL, '', '', 4),
                ('2026-09-07T00:00:00Z', '2026-09-07T00:00:00Z', 60, 0, 'Drill', NULL, '', '', 4);
            """);
        await migrator.MigrateAsync();
        var migrated = await db.Sessions.AsNoTracking().ToListAsync();
        var preserved = Assert.Single(migrated, s => s.ExternalWorkoutId == 1);
        Assert.Equal(1, preserved.ExternalWorkoutId);
        Assert.Equal(5, preserved.EnergyLevel);
        Assert.Equal("Practice", preserved.SessionType);
        Assert.Equal(SessionValueSource.Unverified, preserved.EnergyLevelSource);
        Assert.Equal(SessionValueSource.Unverified, preserved.SessionTypeSource);
        Assert.Contains(migrated, s => s.EnergyLevel == 5 && s.ReportedEnergyLevel is null && s.ReportedSessionType == "Match");
        Assert.Contains(migrated, s => s.ReportedEnergyLevel == 8 && s.SessionType == "Practice" && s.ReportedSessionType is null);
        Assert.Contains(migrated, s => s.ReportedEnergyLevel == 0 && s.ReportedSessionType == "Drill");
        await AskAsync(host, "summary");
        Assert.Contains("Average reported energy level: 4.0/10 across 2 reported session(s)", ollama.Prompt);
        Assert.Contains("2 unverified historical energy value(s) excluded", ollama.Prompt);
        Assert.Contains("2 unverified historical session type(s) excluded", ollama.Prompt);
        Assert.DoesNotContain("Energy 5/10", ollama.Prompt);
        Assert.DoesNotContain(", Practice", ollama.Prompt);

        await SaveManualAsync(host, new() { ["Session.EnergyLevel"] = "5", ["Session.SessionType"] = "Practice" });
        await AskAsync(host, "summary");
        Assert.Contains("Average reported energy level: 4.3/10 across 3 reported session(s)", ollama.Prompt);
        Assert.Contains("Energy 5/10", ollama.Prompt);

        await SavePhoneAsync(host, 2);
        Assert.Contains(await db.Sessions.AsNoTracking().ToListAsync(),
            s => s.ExternalWorkoutId == 2 && s.EnergyLevel == null && s.SessionType == null);
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previousMigration));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Contains("feedback provenance", error.MessageText);
        // Newer migrations can already have rolled back; restore the current journal schema first.
        await migrator.MigrateAsync();
        Assert.True(await db.Sessions.AnyAsync(s => s.ExternalWorkoutId == 2 && s.EnergyLevel == null));
    }

    /// <summary>Verifies a downgrade cannot discard the selected focus or a skipped practice.</summary>
    [PostgresFact]
    public async Task Migration_PracticeFocusPreventsLossyRollback()
    {
        await using var host = await ConnectorTestHost.StartWebAsync();
        await PostFormAsync(host, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.SingleAsync();
        var migrator = db.GetService<IMigrator>();
        // Seed a skipped visit from before Quick log receipts guarded their own rollback.
        await migrator.MigrateAsync("20261222104905_SessionEditRevision");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Sessions" ("Date","CreatedAt","DurationMinutes","BreakdownAreas","BreakdownReasons",
                "EnergyLevelSource","SessionTypeSource","SkippedGoalId","PlayerId")
            SELECT '2026-09-10T00:00:00Z','2026-09-10T00:00:00Z',30,'','',0,0,"Id","PlayerId"
            FROM "DevelopmentGoals" WHERE "Id" = {goal.Id};
            """);
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => migrator.MigrateAsync("20260915061206_AddDiagnosticBatches"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Contains("practice focus", error.MessageText);
        await migrator.MigrateAsync();
        Assert.Equal(goal.Id, (await db.Sessions.AsNoTracking().SingleAsync()).SkippedGoalId);
    }

    /// <summary>Saves only fields accepted by the actual phone endpoint.</summary>
    private static async Task SavePhoneAsync(ConnectorTestHost host, int workoutId)
    {
        using var response = await host.Client.PostAsJsonAsync("/api/connectors/session-log",
            new SessionLogRequest(workoutId, 4, [], null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Submits deterministic manual form data through Razor Pages and antiforgery.</summary>
    private static Task<string> SaveManualAsync(ConnectorTestHost host, Dictionary<string, string> fields)
    {
        fields.TryAdd("Session.Date", "2026-09-10");
        fields.TryAdd("Session.DurationMinutes", "60");
        fields.TryAdd("Session.SessionRating", "4");
        return PostFormAsync(host, "/LogSession", "/LogSession", fields);
    }

    /// <summary>Uses the page-issued antiforgery token and the client's cookie jar.</summary>
    private static async Task<string> PostFormAsync(
        ConnectorTestHost host, string formRoute, string postRoute, Dictionary<string, string> fields)
    {
        using var response = await ConnectorTestHost.SubmitAsync(host.Client, formRoute, postRoute, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>Exercises the real context builder, provider selection and fallback.</summary>
    private static async Task<string> AskAsync(ConnectorTestHost host, string question)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CoachService>().AskCoachAsync(question);
    }

    /// <summary>Parses the JSON actually embedded in the home page's energy dataset.</summary>
    private static JsonDocument ReadEnergyChart(string html)
    {
        var match = Regex.Match(html, @"label: 'Energy',\s*data: (\[[^\]]*\])");
        Assert.True(match.Success);
        return JsonDocument.Parse(match.Groups[1].Value);
    }

    /// <summary>Creates synthetic traces that the real analytics must classify and measure.</summary>
    private static ExternalWorkout AnalysedFixture(int id, string scenario)
    {
        var workout = ConnectorTestHost.Workout(id, scenario == "recent" ? 1 : id + 5);
        workout.MaxHeartRateBpm = 200;
        if (scenario == "missing") return workout;
        var samples = Enumerable.Range(0, 180).Select(i => new HeartRateSample
        {
            Time = workout.StartedAt.AddSeconds(i * 10),
            BeatsPerMinute = scenario switch
            {
                "light" => 110,
                "drift" => i < 60 ? 180 : i < 120 ? 140 : 150,
                "falling" => i < 60 ? 180 : i < 120 ? 150 : 140,
                "steady" => i < 60 ? 180 : 140,
                _ => 180
            }
        }).ToList();
        workout.HeartRateSampleCount = samples.Count;
        workout.HeartRateSamples = JsonSerializer.Serialize(samples);
        return workout;
    }

    /// <summary>Rejects the causal and medical claims this foundation explicitly removes.</summary>
    private static void AssertNoUnsupportedClaims(string text)
    {
        foreach (var claim in new[]
        {
            "limiter is endurance", "tennis stays the same", "same tennis",
            "conditioning is the limiter", "block to extend", "endurance both look sound",
            "Nothing in the wearable data is holding you back", "won't move your fitness",
            "usual culprit", "pain levels look good", "vibration dampener", "Rotator cuff strengthening",
            "aerobic fitness moving", "usually means accumulated fatigue", "you hold your level to the end"
        })
            Assert.DoesNotContain(claim, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Captures only the outgoing HTTP boundary; no actual model is contacted.</summary>
    private class RecordingOllama : HttpMessageHandler
    {
        internal string Prompt { get; private set; } = string.Empty;

        /// <summary>Reads the production prompt and returns a synthetic model response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Prompt = body.RootElement.GetProperty("messages").EnumerateArray()
                .Single(m => m.GetProperty("role").GetString() == "system").GetProperty("content").GetString()!;
            return Respond();
        }

        /// <summary>Supplies a valid Ollama response envelope.</summary>
        protected virtual HttpResponseMessage Respond() => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { message = new { content = "Synthetic coaching response." } })
        };
    }

    /// <summary>Exercises the real fallback after an outgoing dependency failure.</summary>
    private sealed class UnavailableOllama : RecordingOllama
    {
        /// <summary>Fails only the external HTTP boundary.</summary>
        protected override HttpResponseMessage Respond() => throw new HttpRequestException("Synthetic Ollama outage.");
    }
}
