using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>A suggested drill becomes a goal only when the player chooses it.</summary>
internal sealed record PracticeDrill(
    string Id, string Name, string Category, string Instructions, string Repeat, string Variation);

/// <summary>Adapts the next exercise without changing a goal or its check-in history.</summary>
internal sealed class PracticeDrills
{
    internal const string Suggested = "suggested";

    private static readonly PracticeDrill Rally = new("rally", "Five in a row", GoalCategories.Fundamentals,
        "Rally crosscourt with a partner. Keep five of your forehands in play in a row, then start another round.",
        "Repeat the crosscourt rally. Count how many times you reach five forehands in a row.",
        "Start a point with a crosscourt rally. Keep the first five forehands in play before changing direction.");

    private static readonly PracticeDrill Serve = new("serve", "Second serve targets", GoalCategories.Technique,
        "Pick a wide target inside the service box. Hit five second serves from each side and count how many reach your target.",
        "Repeat the ten second serves with the same wide target. Count hits on each side separately.",
        "Alternate sides for ten second serves. Call your target before each toss and count how many you hit.");

    private static readonly PracticeDrill Reset = new("reset", "Reset between points", GoalCategories.Mental,
        "After each point, take one calm breath and choose a target for the next point. Try it for one game.",
        "Repeat the breath and target routine for one game. Notice when you remember it without a prompt.",
        "Play a tie-break. After each point, pause for one breath and name your next target.");

    internal static IReadOnlyList<PracticeDrill> Catalog { get; } = [Rally, Serve, Reset];
    internal IReadOnlyList<PracticeDrill> Options { get; }
    internal PracticeDrill Starter => Options[0];

    /// <summary>Order the choices by practice setting and scale the task to the player's level.</summary>
    internal PracticeDrills(string? level, string? style)
    {
        if (level is null || style is null)
        {
            Options = Catalog;
            return;
        }

        var rally = RallyFor(level, style);
        var serve = ServeFor(level);
        var reset = ResetFor(level, style);
        Options = style switch
        {
            PlayerPreferences.Solo => [serve, rally, reset],
            PlayerPreferences.Match => [reset, serve, rally],
            PlayerPreferences.Partner or PlayerPreferences.Coached => [rally, serve, reset],
            _ => Catalog
        };
    }

    /// <summary>Match the stored drill text too: a personal cue can have the same name.</summary>
    internal PracticeDrill? ForGoal(DevelopmentGoal goal)
    {
        if (goal.Status != GoalStatuses.Active) return null;
        var original = Catalog.FirstOrDefault(d => d.Name == goal.Name && d.Instructions == goal.Description);
        return original is null ? null : Options.Single(d => d.Id == original.Id);
    }

    /// <summary>Use the same first exercise on Today and the goal pages.</summary>
    internal string? InstructionsFor(DevelopmentGoal goal) => ForGoal(goal)?.Instructions ?? goal.Description;

    /// <summary>Keep the five-shot target possible with or without a hitting partner.</summary>
    private static PracticeDrill RallyFor(string level, string style)
    {
        var setup = style switch
        {
            PlayerPreferences.Solo => "Drop a ball, let it bounce and hit a forehand. Use a fresh ball for each shot.",
            PlayerPreferences.Coached => "Ask your coach to feed five forehands and watch where they land.",
            PlayerPreferences.Match => "Use the warm-up rally before your match.",
            _ => "Rally crosscourt with a partner."
        };
        var target = level switch
        {
            PlayerPreferences.Beginner => "From the service line, aim five in a row into the opposite service box.",
            PlayerPreferences.Advanced => "Land five crosscourt forehands in a row beyond the service line.",
            _ => "Keep five crosscourt forehands in play in a row."
        };
        return Rally with
        {
            Instructions = $"{setup} {target}",
            Repeat = $"{setup} {target} Count successful sets.",
            Variation = $"{setup} Hit four forehands crosscourt, then aim the fifth down the middle."
        };
    }

    /// <summary>Start with a generous target before asking for deliberate placement.</summary>
    private static PracticeDrill ServeFor(string level) => level switch
    {
        PlayerPreferences.Beginner => Serve with
        {
            Instructions = "Aim for the middle of the service box. Hit five second serves from each side at an easy pace. Count how many go in.",
            Repeat = "Repeat the ten serves to the middle. Count how many land in from each side.",
            Variation = "Alternate sides for ten easy serves. Keep aiming for the middle of the box."
        },
        PlayerPreferences.Advanced => Serve with
        {
            Instructions = "Call wide or down the T before each second serve. Hit five from each side and count the targets you reach.",
            Repeat = "Serve ten more balls to the harder target. Keep a separate count for each side.",
            Variation = "Play ten second serves at 30-all. Alternate wide and down the T, calling the target before you toss."
        },
        _ => Serve
    };

    /// <summary>Rehearse a reset alone, in a game or under a practice score.</summary>
    private static PracticeDrill ResetFor(string level, string style)
    {
        if (style == PlayerPreferences.Solo)
            return Reset with
            {
                Instructions = "After each point, take one calm breath and pick a target. Treat each practice serve as a point.",
                Repeat = "Try the same reset between ten serves. Count how often you remembered it.",
                Variation = "Alternate service sides. Before each serve, pause for a breath and choose your next target."
            };

        return level switch
        {
            PlayerPreferences.Beginner => Reset with
            {
                Instructions = "For the first three points of a game, pause for one breath before the next point.",
                Repeat = "Repeat the pause for a whole game. Notice when you remember it on your own.",
                Variation = "After each point, take one breath and pick a target for the next shot."
            },
            PlayerPreferences.Advanced => Reset with
            {
                Instructions = "Start a practice game at 30-all. After every point, take one breath and choose your next target.",
                Repeat = "Start at 30-all again. Count the points where you reset without a prompt.",
                Variation = "Play a tie-break from 5-all. Reset and choose your first target before each point."
            },
            _ => Reset
        };
    }
}
