using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Services;
using static TennisIntelligence.Tests.ConnectorTestHost;

namespace TennisIntelligence.Tests;

/// <summary>Exercises invitations, sign-in and journal isolation through independent browser cookie jars.</summary>
public sealed class PlayerAccountTests
{
    private const string Passphrase = "synthetic tennis test phrase";

    /// <summary>Verifies private pages and owner-only operations require the correct signed-in identity.</summary>
    [Fact]
    public async Task PrivatePages_RequireLoginAndKeepDeviceActionsOwnerOnly()
    {
        await using var host = await StartWebAsync();
        using var browser = Browser(host);
        foreach (var route in new[] { "/", "/History", "/EditSession/1", "/Profile", "/Invite", "/Coach", "/Imports", "/Diagnostics" })
        {
            using var response = await browser.GetAsync(route);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Login", response.Headers.Location?.OriginalString);
        }
        using var denied = await browser.PostAsync("/?handler=QuickLog", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        using var saveDenied = await browser.PostAsync(QuickLogPost, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, saveDenied.StatusCode);
        using var editDenied = await browser.PostAsync("/EditSession/1", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, editDenied.StatusCode);
        await EnrollAsync(host, browser, "visitor");
        foreach (var route in new[] { "/Invite", "/Imports", "/Diagnostics" })
        {
            using var response = await browser.GetAsync(route);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var mutation = await SubmitAsync(browser, "/Profile", route, new());
            Assert.Equal(HttpStatusCode.Forbidden, mutation.StatusCode);
        }
        using var noToken = await browser.PostAsync("/Profile?handler=Logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var device = await browser.GetAsync("/api/connectors/workouts");
        Assert.Equal(HttpStatusCode.Unauthorized, device.StatusCode);
        browser.DefaultRequestHeaders.Add(ConnectorOptions.ApiKeyHeader, ApiKey);
        using var mismatch = await browser.GetAsync("/api/connectors/workouts");
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.StatusCode);
    }

    /// <summary>Verifies credentials and the initial focus persist while profile edits leave goals alone.</summary>
    [Fact]
    public async Task Onboarding_RestoresOnlyTheSignedInPlayersProfileAndJournal()
    {
        await using var host = await StartWebAsync();
        using var a = Browser(host);
        using var b = Browser(host);
        await EnrollAsync(host, a, "Player.One");
        await EnrollAsync(host, b, "player-two");
        using var invalid = await SubmitAsync(a, "/Profile", "/Profile", Profile("invalid", "8", "Rally", "No goal"));
        Assert.Contains("validation-summary-errors", await invalid.Content.ReadAsStringAsync());
        using var missingGoal = await SubmitAsync(a, "/Profile", "/Profile", Profile("Beginner", "2", "Solo drills", ""));
        Assert.Contains("Choose one goal", await missingGoal.Content.ReadAsStringAsync());
        Assert.DoesNotContain("Weekly goal: 2", await a.GetStringAsync("/"));

        var first = await SetUpAsync(a, "First focus");
        var second = await SetUpAsync(b, "First focus");
        Assert.NotEqual(first, second);
        await LogAsync(a, first, "One private reminder");
        await LogAsync(b, second, "Other private reminder");
        using var edit = await SubmitAsync(a, "/Profile", "/Profile", Profile("Advanced", "4", "Match play", ""));
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        using var logout = await SubmitAsync(a, "/Profile", "/Profile?handler=Logout", new());
        Assert.Equal("/Login", logout.Headers.Location?.OriginalString);
        using var signedOut = await a.GetAsync("/History");
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        using var badLogin = await SubmitAsync(a, "/Login", "/Login", new()
        {
            ["Username"] = "player.one",
            ["Password"] = "not the correct passphrase"
        });
        Assert.Contains("username or password is incorrect", await badLogin.Content.ReadAsStringAsync());
        using var login = await SubmitAsync(a, "/Login", "/Login", new()
        {
            ["Username"] = "player.one",
            ["Password"] = Passphrase,
            ["ReturnUrl"] = "https://example.invalid/not-local"
        });
        Assert.Equal("/", login.Headers.Location?.OriginalString);
        var today = await a.GetStringAsync("/");
        Assert.Contains("Advanced", today);
        Assert.Contains("Weekly goal: 4 sessions", today);
        Assert.Contains("1 of 4 sessions", today);
        Assert.Contains("Match play", today);
        Assert.Contains("One private reminder", today);
        Assert.DoesNotContain("Other private reminder", today);
        var otherToday = await b.GetStringAsync("/");
        Assert.Contains("Weekly goal: 2 sessions", otherToday);
        Assert.Contains("1 of 2 sessions", otherToday);
        Assert.DoesNotContain("One private reminder", await b.GetStringAsync("/History"));
        Assert.DoesNotContain("First focus", await host.Client.GetStringAsync("/Goals"));
        Assert.DoesNotContain("First focus", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies the same form ID cannot confirm another player's private save.</summary>
    [Fact]
    public async Task QuickLog_ReceiptsAreScopedToTheSignedInPlayer()
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "hitter");
        await SetUpAsync(player, "Watch the ball");
        const string route = "/?handler=QuickLog";
        var fields = new Dictionary<string, string> { ["QuickDuration"] = "30", ["QuickNote"] = "Owner only" };
        using var saved = await SubmitAsync(host.Client, route, QuickLogPost, fields);
        fields["QuickNote"] = "Another player";
        using var second = await SubmitAsync(player, route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        var journal = await player.GetStringAsync("/History");
        Assert.Contains("Another player", journal);
        Assert.DoesNotContain("Owner only", journal);
        Assert.Contains("Owner only", await host.Client.GetStringAsync("/History"));
        Assert.DoesNotContain("Another player", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies the suggested first exercise fits the player on Today and both goal pages.</summary>
    [Theory]
    [InlineData("Beginner", "Solo drills", "Second serve targets", "Aim for the middle of the service box")]
    [InlineData("Advanced", "Solo drills", "Second serve targets", "Call wide or down the T")]
    [InlineData("Intermediate", "Partner rallies", "Five in a row", "Rally crosscourt with a partner")]
    [InlineData("Beginner", "Coached practice", "Five in a row", "Ask your coach to feed five forehands")]
    [InlineData("Advanced", "Match play", "Reset between points", "Start a practice game at 30-all")]
    public async Task Onboarding_SuggestedDrillMatchesLevelAndStyle(string level, string style, string name, string exercise)
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "trainee");
        var profile = Profile(level, "3", style, "");
        profile["DrillId"] = "suggested";
        using var saved = await SubmitAsync(player, "/Profile", "/Profile", profile);
        Assert.Equal("/", saved.Headers.Location?.OriginalString);

        var today = await player.GetStringAsync("/");
        var card = Regex.Match(today, "<section class=\"practice-card\".*?</section>", RegexOptions.Singleline).Value;
        Assert.Contains($"id=\"focusName\">{name}", card);
        Assert.Contains(exercise, card);
        var link = Regex.Match(card, "href=\"(/GoalDetail/\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(link);
        Assert.Contains(exercise, await player.GetStringAsync(link));
        Assert.Contains(exercise, await player.GetStringAsync("/Goals"));
        Assert.Contains("Your first hit goes here", await player.GetStringAsync("/History"));
    }

    /// <summary>Verifies changing practice style updates the drill without replacing a chosen focus or its notes.</summary>
    [Fact]
    public async Task Profile_AdaptsTheNextDrillAndPreservesTheOriginalGoal()
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "rallier");
        var solo = Profile("Beginner", "3", "Solo drills", "");
        solo["DrillId"] = "rally";
        using var initial = await SubmitAsync(player, "/Profile", "/Profile", solo);
        var first = await player.GetStringAsync("/");
        Assert.Contains("id=\"focusName\">Five in a row", first);
        Assert.Contains("Drop a ball", first);
        Assert.DoesNotContain("with a partner", first);
        var goal = Regex.Match(first, "href=\"/GoalDetail/(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(goal);
        await LogAsync(player, goal, "Leave room for the bounce");

        using var updated = await SubmitAsync(player, "/Profile", "/Profile", Profile("Advanced", "3", "Partner rallies", ""));
        var next = await player.GetStringAsync("/");
        Assert.Contains($"href=\"/GoalDetail/{goal}\"", next);
        Assert.Contains("beyond the service line", next);
        Assert.Contains("Count successful sets", next);
        Assert.Contains("Leave room for the bounce", next);
        Assert.Contains("1 of 3 sessions", next);
        Assert.DoesNotContain("Drop a ball", next);
        Assert.Contains("Leave room for the bounce", await player.GetStringAsync($"/GoalDetail/{goal}"));
    }

    /// <summary>Verifies a closed goal keeps its exercise when reopened from Journal after a profile change.</summary>
    [Theory]
    [InlineData("Complete")]
    [InlineData("Archive")]
    public async Task Journal_ClosedDrillKeepsThePlayersInstructions(string action)
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "trainee");
        var profile = Profile("Beginner", "2", "Solo drills", "");
        profile["DrillId"] = "suggested";
        using var saved = await SubmitAsync(player, "/Profile", "/Profile", profile);
        var goal = Regex.Match(await player.GetStringAsync("/"), "href=\"/GoalDetail/(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(goal);
        await LogAsync(player, goal, "Keep aiming for the middle");
        var link = Regex.Match(await player.GetStringAsync("/History"), "href=\"(/GoalDetail/\\d+)\"").Groups[1].Value;
        Assert.Equal($"/GoalDetail/{goal}", link);
        const string instruction = "Aim for the middle of the service box";
        Assert.Contains(instruction, await player.GetStringAsync(link));

        using var closed = await SubmitAsync(player, "/Goals", $"/Goals?handler={action}&id={goal}", new());
        Assert.Equal(HttpStatusCode.Redirect, closed.StatusCode);
        Assert.Contains(instruction, await player.GetStringAsync(link));
        using var updated = await SubmitAsync(player, "/Profile", "/Profile", Profile("Advanced", "3", "Match play", ""));
        Assert.Contains(link, await player.GetStringAsync("/History"));
        var historical = await player.GetStringAsync(link);
        Assert.Contains(instruction, historical);
        Assert.Contains("Keep aiming for the middle", historical);
        Assert.DoesNotContain("Pick a wide target", historical);
    }

    /// <summary>Verifies a personal cue named after a drill does not acquire its instructions.</summary>
    [Fact]
    public async Task Onboarding_PersonalCueWithDrillNameStaysPersonal()
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "solo");
        var goal = await SetUpAsync(player, "Five in a row");
        await LogAsync(player, goal, "My own cue");
        var today = await player.GetStringAsync("/");
        Assert.Contains("Repeat the same exercise with this cue", today);
        Assert.DoesNotContain("Drop a ball", today);
        Assert.DoesNotContain("Drop a ball", await player.GetStringAsync($"/GoalDetail/{goal}"));
    }

    /// <summary>Verifies the next drill, recap and Sunday reset through an invited player's journal.</summary>
    [Fact]
    public async Task Today_WeeklyPlanFollowsThePlayersServeCheckIns()
    {
        var clock = new TestClock { UtcNow = new DateTimeOffset(2026, 9, 9, 9, 0, 0, TimeSpan.Zero) };
        await using var host = await StartWebAsync(timeProvider: clock);
        using var player = Browser(host);
        await EnrollAsync(host, player, "server");
        var profile = Profile("Intermediate", "2", "Solo drills", "");
        profile["DrillId"] = "serve";
        using var saved = await SubmitAsync(player, "/Profile", "/Profile", profile);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        var first = await player.GetStringAsync("/");
        Assert.Contains("0 of 2 sessions", first);
        Assert.Contains("Session 1 of 2", first);
        Assert.Contains("Hit five second serves from each side", first);
        Assert.Contains("Your first hit goes here", await player.GetStringAsync("/History"));
        var goal = Regex.Match(first, "href=\"/GoalDetail/(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(goal);
        await LogAsync(player, goal, "Give myself more room");

        clock.UtcNow = clock.UtcNow.AddDays(2);
        var second = await player.GetStringAsync("/");
        Assert.Contains("1 of 2 sessions", second);
        Assert.Contains("Session 2 of 2", second);
        Assert.Contains("Repeat the ten second serves", second);
        Assert.Contains("Give myself more room", second);
        Assert.DoesNotContain("Give myself more room", await host.Client.GetStringAsync("/"));

        using var switchFocus = await SubmitAsync(player, "/", "/?handler=Focus", new() { ["drillId"] = "reset" });
        Assert.Equal(HttpStatusCode.Redirect, switchFocus.StatusCode);
        var changed = await player.GetStringAsync("/");
        Assert.Contains("1 of 2 sessions", changed);
        Assert.Contains("After each point, take one calm breath", changed);
        Assert.DoesNotContain("Give myself more room", changed);
        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        using var resume = await SubmitAsync(player, "/", "/?handler=Focus", new() { ["goalId"] = goal });
        Assert.Equal(HttpStatusCode.Redirect, resume.StatusCode);
        Assert.Contains("Repeat the ten second serves", await player.GetStringAsync("/"));
        await LogAsync(player, goal, "Aim a little wider");

        var recap = await player.GetStringAsync("/");
        Assert.Contains("2 of 2 sessions", recap);
        Assert.Contains("Target met", recap);
        Assert.Contains("2 check-ins on this focus", recap);
        Assert.DoesNotContain("Hit five second serves from each side", recap);
        Assert.DoesNotContain("Session 3 of 2", recap);

        using var revised = await SubmitAsync(player, "/Profile", "/Profile", Profile("Intermediate", "3", "Solo drills", ""));
        Assert.Equal(HttpStatusCode.Redirect, revised.StatusCode);
        var expanded = await player.GetStringAsync("/");
        Assert.Contains("Session 3 of 3", expanded);
        Assert.Contains("Alternate sides for ten second serves", expanded);

        clock.UtcNow = clock.UtcNow.AddDays(2);
        var sunday = await player.GetStringAsync("/");
        Assert.Contains("0 of 3 sessions", sunday);
        Assert.Contains("Session 1 of 3", sunday);
        Assert.Contains("Aim a little wider", sunday);
        Assert.Contains("2 sessions &middot; 70 min on court", sunday);
        Assert.DoesNotContain("Target met", sunday);
    }

    /// <summary>Verifies a saved coaching link cannot display another player's goal after sign-out.</summary>
    [Fact]
    public async Task Coach_ResolvesGoalLinksInTheCurrentJournal()
    {
        await using var host = await StartWebAsync();
        using var browser = Browser(host);
        await EnrollAsync(host, browser, "partner");
        var goal = await SetUpAsync(browser, "Personal return cue");
        var detail = await browser.GetStringAsync($"/GoalDetail/{goal}");
        var link = Regex.Match(detail, "href=\"(/Coach\\?goalId=\\d+)\"");
        Assert.True(link.Success);
        Assert.DoesNotContain("/Coach?prompt=", detail);
        var url = link.Groups[1].Value;
        Assert.Contains("Personal return cue", await browser.GetStringAsync(url));
        using var logout = await SubmitAsync(browser, "/Profile", "/Profile?handler=Logout", new());
        await SignInOwnerAsync(browser);
        Assert.DoesNotContain("Personal return cue", await browser.GetStringAsync(url));
        Assert.DoesNotContain("Personal return cue", await browser.GetStringAsync("/Coach?prompt=Personal%20return%20cue"));
    }

    /// <summary>Verifies a player can update preferences after their last goal is complete.</summary>
    [Fact]
    public async Task Profile_EditingAfterCompletionDoesNotCreateAReplacementGoal()
    {
        await using var host = await StartWebAsync();
        using var browser = Browser(host);
        await EnrollAsync(host, browser, "partner");
        var goal = await SetUpAsync(browser, "Finish this goal");
        using var complete = await SubmitAsync(browser, "/Goals", $"/Goals?handler=Complete&id={goal}", new());
        Assert.Equal(HttpStatusCode.Redirect, complete.StatusCode);
        using var edit = await SubmitAsync(browser, "/Profile", "/Profile", Profile("Advanced", "4", "Match play", ""));
        Assert.Equal("/", edit.Headers.Location?.OriginalString);
        var today = await browser.GetStringAsync("/");
        Assert.Contains("Weekly goal: 4 sessions", today);
        Assert.Contains("Log without a goal", today);
        Assert.Contains("id=\"focusName\">Reset between points", today);
        Assert.Contains("Start a practice game at 30-all", today);
        Assert.DoesNotContain("Finish this goal", today);
    }

    /// <summary>Verifies a closed goal leaves a recoverable draft without transferring its note to another goal.</summary>
    [Fact]
    public async Task DetailedLog_GoalClosedInAnotherTabPreservesTheRemainingDraft()
    {
        await using var host = await StartWebAsync();
        using var browser = Browser(host);
        await EnrollAsync(host, browser, "partner");
        var closed = await SetUpAsync(browser, "Early preparation");
        using var add = await SubmitAsync(browser, "/", "/?handler=Focus", new() { ["Cue"] = "Footwork" });
        var active = Regex.Match(await browser.GetStringAsync("/"), "href=\"/GoalDetail/(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(active);
        using var archive = await SubmitAsync(browser, "/Goals", $"/Goals?handler=Archive&id={closed}", new());
        using var draft = await SubmitAsync(browser, "/LogSession", "/LogSession", new()
        {
            ["Session.DurationMinutes"] = "55",
            ["Session.Notes"] = "Keep the session draft",
            ["GoalCheckIns[0].GoalId"] = closed,
            ["GoalCheckIns[0].WorkedOnIt"] = "true",
            ["GoalCheckIns[0].Note"] = "Preparation note",
            ["GoalCheckIns[1].GoalId"] = active,
            ["GoalCheckIns[1].WorkedOnIt"] = "true",
            ["GoalCheckIns[1].HowItFelt"] = "Clicked",
            ["GoalCheckIns[1].Note"] = "Footwork note"
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var page = await draft.Content.ReadAsStringAsync();
        Assert.Contains("no longer active", page);
        Assert.Contains("Keep the session draft", page);
        Assert.Contains("Preparation note", page);
        Assert.Contains("value=\"Footwork note\"", page);
        Assert.DoesNotContain("value=\"Preparation note\"", page);
        Assert.Contains("Your first hit goes here", await browser.GetStringAsync("/History"));
    }

    /// <summary>Verifies corrections move the reminder between skipped and rated visits without duplicating play.</summary>
    [Fact]
    public async Task EditSession_CorrectsMinutesAndCheckInOnTheSameVisit()
    {
        await using var host = await StartWebAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "hitter");
        var goal = await SetUpAsync(player, "Stay balanced");
        await LogAsync(player, goal, "Original reminder");
        var journal = await player.GetStringAsync("/History");
        var link = Regex.Match(journal, "href=\"(/EditSession/\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(link);
        var form = await player.GetStringAsync(link);
        Assert.Contains("Stay balanced", form);
        Assert.Contains("Original reminder", form);
        var fields = EditFields(form, "50");
        fields["Edit.CheckIns[0].GoalId"] = goal;
        fields["Edit.CheckIns[0].Feeling"] = "Skipped";
        fields["Edit.CheckIns[0].Note"] = "Try in warm-up";
        using var skip = await SubmitAsync(player, link, link, fields);
        Assert.Equal("/History", skip.Headers.Location?.OriginalString);
        var today = await player.GetStringAsync("/");
        Assert.Contains("1 of 2 sessions", today);
        Assert.Contains("50 min", today);
        Assert.Contains("Try in warm-up", today);
        Assert.DoesNotContain("Original reminder", today);
        Assert.DoesNotContain("How this focus felt", today);
        Assert.Contains("Not practised", await player.GetStringAsync("/History"));

        fields = EditFields(await player.GetStringAsync(link), "50");
        fields["Edit.CheckIns[0].GoalId"] = goal;
        fields["Edit.CheckIns[0].Feeling"] = "Clicked";
        fields["Edit.CheckIns[0].Note"] = "Keep <steady>";
        using var corrected = await SubmitAsync(player, link, link, fields);
        Assert.Equal("/History", corrected.Headers.Location?.OriginalString);
        var after = await player.GetStringAsync("/");
        Assert.Contains("Clicked", after);
        Assert.Contains("Keep &lt;steady&gt;", after);
        Assert.DoesNotContain("Try in warm-up", after);
        Assert.Contains("Keep &lt;steady&gt;", await player.GetStringAsync($"/GoalDetail/{goal}"));
        Assert.Contains("1 session recorded", await player.GetStringAsync("/History"));
        Assert.DoesNotContain("Keep &lt;steady&gt;", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies foreign goals, sessions and workouts cannot be viewed, linked or modified.</summary>
    [Fact]
    public async Task Journal_ForeignReferencesAreRejectedWithoutChangingEitherJournal()
    {
        await using var host = await StartWebAsync();
        await host.SeedAsync(Workout(1));
        using var saved = await host.Client.PostAsJsonAsync("/api/connectors/session-log",
            new SessionLogRequest(1, 4, [], "Serve"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var ownerGoal = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["Cue"] = "Owners target" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.SingleAsync();
        var hit = await db.Sessions.SingleAsync();
        using var player = Browser(host);
        await EnrollAsync(host, player, "visitor");
        var ownId = await SetUpAsync(player, "Personal target");
        await LogAsync(player, ownId, "My own entry");

        using var detail = await player.GetAsync($"/GoalDetail/{goal.Id}");
        Assert.Equal("/Goals", detail.Headers.Location?.OriginalString);
        var foreign = $"/EditSession/{hit.Id}";
        using var forbidden = await player.GetAsync(foreign);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var overwrite = await SubmitAsync(player, "/History", foreign, EditFields(await host.Client.GetStringAsync(foreign), "44"));
        Assert.Equal(HttpStatusCode.NotFound, overwrite.StatusCode);
        var own = Regex.Match(await player.GetStringAsync("/History"), "href=\"(/EditSession/\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(own);
        var form = EditFields(await player.GetStringAsync(own), "44");
        form["Edit.CheckIns[0].GoalId"] = goal.Id.ToString();
        form["Edit.CheckIns[0].Feeling"] = "Clicked";
        form["Edit.CheckIns[0].Note"] = "Not my goal";
        using var relink = await SubmitAsync(player, own, own, form);
        Assert.Equal(HttpStatusCode.NotFound, relink.StatusCode);
        Assert.Contains("35 min", await player.GetStringAsync("/History"));
        Assert.Equal(hit.DurationMinutes, (await db.Sessions.AsNoTracking().SingleAsync()).DurationMinutes);
        foreach (var post in new[] { $"/Goals?handler=Complete&id={goal.Id}", $"/Goals?handler=Archive&id={goal.Id}",
                                     $"/History?handler=Delete&id={hit.Id}" })
        {
            using var rejected = await SubmitAsync(player, "/History", post, new());
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        }
        using var quick = await SubmitAsync(player, "/?handler=QuickLog", QuickLogPost, new()
        {
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = "Clicked"
        });
        Assert.Contains("no longer active", await quick.Content.ReadAsStringAsync());
        using var check = await SubmitAsync(player, "/LogSession", "/LogSession", new()
        {
            ["Session.DurationMinutes"] = "35",
            ["GoalCheckIns[0].GoalId"] = goal.Id.ToString(),
            ["GoalCheckIns[0].WorkedOnIt"] = "true"
        });
        Assert.Equal(HttpStatusCode.NotFound, check.StatusCode);
        using var link = await SubmitAsync(player, "/LogSession", "/LogSession", new()
        {
            ["Session.DurationMinutes"] = "35",
            ["Session.ExternalWorkoutId"] = "1"
        });
        Assert.Equal(HttpStatusCode.NotFound, link.StatusCode);
        Assert.Contains("1 session recorded", await player.GetStringAsync("/History"));
        Assert.Contains("Owners target", await host.Client.GetStringAsync("/"));
        Assert.Single(await db.Sessions.AsNoTracking().ToListAsync());
        Assert.Empty(await db.GoalCheckIns.AsNoTracking().ToListAsync());
    }

    /// <summary>Verifies rejected enrollment does not consume the code and successful enrollment does.</summary>
    [Fact]
    public async Task Invitations_RejectReservedNamesExpiredCodesAndReuse()
    {
        var clock = new TestClock();
        await using var host = await StartWebAsync(timeProvider: clock);
        using var player = Browser(host);
        using var other = Browser(host);
        var code = await InviteAsync(host);
        using var reserved = await SubmitAsync(player, "/Join", "/Join", Registration("OWNER", code));
        Assert.Contains("Check the invitation", await reserved.Content.ReadAsStringAsync());
        using var accepted = await SubmitAsync(player, "/Join", "/Join", Registration("first", code));
        Assert.Equal("/Profile", accepted.Headers.Location?.OriginalString);
        using var reused = await SubmitAsync(other, "/Join", "/Join", Registration("second", code));
        Assert.Contains("Check the invitation", await reused.Content.ReadAsStringAsync());

        var next = await InviteAsync(host);
        using var duplicate = await SubmitAsync(other, "/Join", "/Join", Registration("FIRST", next));
        Assert.Contains("Check the invitation", await duplicate.Content.ReadAsStringAsync());
        clock.UtcNow = clock.UtcNow.AddHours(24);
        using var expired = await SubmitAsync(other, "/Join", "/Join", Registration("second", next));
        Assert.Contains("Check the invitation", await expired.Content.ReadAsStringAsync());
        using var anonymous = await other.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
    }

    /// <summary>Verifies an invitation can create only one committed account across concurrent browsers.</summary>
    [PostgresFact]
    public async Task Invitations_SimultaneousRedemptionsAdmitOnePlayer()
    {
        await using var host = await StartWebAsync();
        using var first = Browser(host);
        using var second = Browser(host);
        var code = await InviteAsync(host);
        var responses = await Task.WhenAll(
            SubmitAsync(first, "/Join", "/Join", Registration("first", code)),
            SubmitAsync(second, "/Join", "/Join", Registration("second", code)));
        try
        {
            Assert.Single(responses, r => r.Headers.Location?.OriginalString == "/Profile");
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
            Assert.Equal(1, await db.Database.SqlQuery<int>(
                $"""SELECT COUNT(*)::int AS "Value" FROM "Players" WHERE "Username" <> 'owner'""").SingleAsync());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    /// <summary>Verifies an existing journal migrates to the owner, not to the first invited account.</summary>
    [PostgresFact]
    public async Task Migration_PreservesOwnersJournalAndDoesNotMergePlayersOnDowngrade()
    {
        const string before = "20261220150452_PracticeFocus";
        await using var host = await StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(before);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "DevelopmentGoals" ("Id","Category","CreatedAt","Name","Status") VALUES
                (87,'Technique','2026-09-04T00:00:00Z','Legacy goal','Active');
            INSERT INTO "Sessions" ("Id","Date","CreatedAt","DurationMinutes","BreakdownAreas","BreakdownReasons",
                "EnergyLevelSource","SessionTypeSource") VALUES
                (89,'2026-09-05T00:00:00Z','2026-09-05T00:00:00Z',30,'','',0,0);
            INSERT INTO "GoalCheckIns" ("GoalId","SessionId","HowItFelt","Note") VALUES (87,89,'Okay','Legacy reminder');
            INSERT INTO "CoachChatEntries" ("Content","Role","Timestamp") VALUES
                ('Legacy conversation','user','2026-09-05T00:00:00Z');
            INSERT INTO "InteractionLogs" ("Action","PageName","Timestamp") VALUES
                ('Legacy interaction','History','2026-09-05T00:00:00Z');
            """);
        await migrator.MigrateAsync();
        Assert.Contains("Legacy reminder", await host.Client.GetStringAsync("/"));
        Assert.Contains("Legacy goal", await host.Client.GetStringAsync("/History"));
        Assert.Contains("Legacy conversation", await host.Client.GetStringAsync("/Coach"));
        Assert.True(await db.InteractionLogs.AnyAsync(l => l.Action == "Legacy interaction"));
        Assert.Contains("Legacy reminder", await host.Client.GetStringAsync("/EditSession/89"));

        using var player = Browser(host);
        await EnrollAsync(host, player, "newcomer");
        var goal = await SetUpAsync(player, "Separate goal");
        using var logged = await SubmitAsync(player, "/LogSession", "/LogSession", new()
        {
            ["Session.Date"] = "2026-09-10",
            ["Session.DurationMinutes"] = "35",
            ["GoalCheckIns[0].GoalId"] = goal,
            ["GoalCheckIns[0].WorkedOnIt"] = "true",
            ["GoalCheckIns[0].Note"] = "Separate note"
        });
        Assert.Equal(HttpStatusCode.Redirect, logged.StatusCode);
        foreach (var route in new[] { "/", "/History", "/Goals", "/Coach", "/Insights" })
            Assert.DoesNotContain("Legacy ", await player.GetStringAsync(route));
        using var chat = await SubmitAsync(player, "/Coach", "/Coach", new() { ["UserMessage"] = "New conversation" });
        Assert.Equal(HttpStatusCode.Redirect, chat.StatusCode);
        Assert.Contains("New conversation", await player.GetStringAsync("/Coach"));
        Assert.DoesNotContain("New conversation", await host.Client.GetStringAsync("/Coach"));
        using var clear = await SubmitAsync(player, "/Coach", "/Coach?handler=Clear", new());
        Assert.Equal(HttpStatusCode.Redirect, clear.StatusCode);
        Assert.DoesNotContain("New conversation", await player.GetStringAsync("/Coach"));
        Assert.Contains("Legacy conversation", await host.Client.GetStringAsync("/Coach"));
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Contains("merging private journals", error.MessageText);
        // A newer migration can roll back before the player boundary refuses to downgrade.
        await migrator.MigrateAsync();
        Assert.Contains("Separate note", await player.GetStringAsync("/History"));

        var fields = EditFields(await host.Client.GetStringAsync("/EditSession/89"), "40");
        fields["Edit.CheckIns[0].GoalId"] = "87";
        fields["Edit.CheckIns[0].Feeling"] = "Okay";
        fields["Edit.CheckIns[0].Note"] = "Legacy reminder";
        using var edited = await SubmitAsync(host.Client, "/EditSession/89", "/EditSession/89", fields);
        var journal = await edited.Content.ReadAsStringAsync();
        Assert.Contains("Session updated.", journal);
        Assert.Contains("40 min", journal);
        Assert.Contains("Legacy reminder", journal);
        Assert.DoesNotContain("Legacy reminder", await player.GetStringAsync("/History"));
    }

    /// <summary>Creates an empty cookie jar without automatically following access redirects.</summary>
    private static HttpClient Browser(ConnectorTestHost host) =>
        new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = host.Client.BaseAddress };

    /// <summary>Obtains a code through the owner-only form.</summary>
    private static async Task<string> InviteAsync(ConnectorTestHost host)
    {
        using var invite = await SubmitAsync(host.Client, "/Invite", "/Invite", new());
        Assert.Equal(HttpStatusCode.OK, invite.StatusCode);
        Assert.True(invite.Headers.CacheControl?.NoStore);
        var match = Regex.Match(await invite.Content.ReadAsStringAsync(), "id=\"inviteCode\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    /// <summary>Supplies only the enrollment form fields.</summary>
    private static Dictionary<string, string> Registration(string username, string code) => new()
    {
        ["Code"] = code,
        ["Username"] = username,
        ["Password"] = Passphrase,
        ["ConfirmPassword"] = Passphrase
    };

    /// <summary>Creates a real account via a fresh invitation.</summary>
    private static async Task EnrollAsync(ConnectorTestHost host, HttpClient browser, string username)
    {
        var code = await InviteAsync(host);
        using var result = await SubmitAsync(browser, "/Join", "/Join", Registration(username, code));
        Assert.Equal("/Profile", result.Headers.Location?.OriginalString);
    }

    /// <summary>Supplies only practice preferences and a player-chosen cue.</summary>
    private static Dictionary<string, string> Profile(string level, string weekly, string style, string cue) => new()
    {
        ["Preferences.Level"] = level,
        ["Preferences.SessionsPerWeek"] = weekly,
        ["Preferences.PracticeStyle"] = style,
        ["Cue"] = cue
    };

    /// <summary>Reads the saved goal's ID from the player's real Today page.</summary>
    private static async Task<string> SetUpAsync(HttpClient browser, string cue)
    {
        using var result = await SubmitAsync(browser, "/Profile", "/Profile", Profile("Beginner", "2", "Solo drills", cue));
        Assert.Equal("/", result.Headers.Location?.OriginalString);
        var home = await browser.GetStringAsync("/");
        Assert.Contains(cue, home);
        var link = Regex.Match(home, "href=\"/GoalDetail/(\\d+)\"");
        Assert.True(link.Success);
        return link.Groups[1].Value;
    }

    /// <summary>Saves a check-in and reminder through Quick log.</summary>
    private static async Task LogAsync(HttpClient browser, string goal, string note)
    {
        using var result = await SubmitAsync(browser, "/?handler=QuickLog", QuickLogPost, new()
        {
            ["QuickGoalId"] = goal,
            ["QuickFeeling"] = "Okay",
            ["QuickNote"] = note,
            ["QuickDuration"] = "35"
        });
        Assert.Equal("/", result.Headers.Location?.OriginalString);
    }
}
