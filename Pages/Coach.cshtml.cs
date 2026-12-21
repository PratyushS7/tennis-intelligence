using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

public sealed class CoachModel : PageModel
{
    private readonly CoachService _coach;
    private readonly InteractionService _interaction;
    private readonly TennisDbContext _db;
    private readonly TimeProvider _timeProvider;
    private const string ChatHistoryKey = "CoachChatHistory";
    private const int MaxChatHistoryMessages = 20;
    private const int MaxUserMessageLength = 2_000;

    public CoachModel(
        CoachService coach,
        InteractionService interaction,
        TennisDbContext db,
        TimeProvider timeProvider)
    {
        _coach = coach;
        _interaction = interaction;
        _db = db;
        _timeProvider = timeProvider;
    }

    [BindProperty]
    [StringLength(MaxUserMessageLength, ErrorMessage = "Messages must be 2,000 characters or fewer.")]
    public string? UserMessage { get; set; }

    public List<ChatMessage> ChatHistory { get; set; } = [];
    public string ProviderName => _coach.ActiveProviderName;

    /// <summary>Resolve a saved link in this journal rather than putting private goal text in browser history.</summary>
    public async Task OnGetAsync(int? goalId, CancellationToken ct)
    {
        ChatHistory = await LoadChatHistoryAsync(ct);
        if (goalId is not > 0) return;

        var name = await _db.DevelopmentGoals.Where(g => g.Id == goalId).Select(g => g.Name).SingleOrDefaultAsync(ct);
        if (name is not null)
            UserMessage = $"How should I work on \"{name}\" in my next session?";
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        ChatHistory = await LoadChatHistoryAsync(ct);
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(UserMessage))
            return Page();

        var response = await _coach.AskCoachAsync(UserMessage, ChatHistory, ct);

        await SaveExchangeAsync(UserMessage, response, ct);

        await _interaction.LogAsync(PageNames.Coach, InteractionActions.CoachAsked);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostQuickAsync(string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > MaxUserMessageLength)
            return BadRequest();

        UserMessage = prompt;
        ChatHistory = await LoadChatHistoryAsync(ct);
        var response = await _coach.AskCoachAsync(prompt, ChatHistory, ct);

        await SaveExchangeAsync(prompt, response, ct);

        await _interaction.LogAsync(PageNames.Coach, InteractionActions.QuickPromptUsed, prompt);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostClearAsync(CancellationToken ct)
    {
        TempData.Remove(ChatHistoryKey);
        await _db.CoachChatEntries.ExecuteDeleteAsync(ct);
        ChatHistory = [];
        await _interaction.LogAsync(PageNames.Coach, InteractionActions.ChatCleared);
        return RedirectToPage();
    }

    private async Task<List<ChatMessage>> LoadChatHistoryAsync(CancellationToken ct)
    {
        // Remove chat data written by older builds through cookie-backed TempData.
        TempData.Remove(ChatHistoryKey);

        var entries = await _db.CoachChatEntries
            .AsNoTracking()
            .OrderByDescending(entry => entry.Id)
            .Take(MaxChatHistoryMessages)
            .OrderBy(entry => entry.Id)
            .ToListAsync(ct);

        return entries
            .Select(entry => new ChatMessage
            {
                Role = entry.Role,
                Content = entry.Content,
                Timestamp = entry.Timestamp
            })
            .ToList();
    }

    private async Task SaveExchangeAsync(
        string userMessage,
        string assistantMessage,
        CancellationToken ct)
    {
        var timestamp = _timeProvider.GetUtcNow();
        _db.CoachChatEntries.AddRange(
            new CoachChatEntry
            {
                Role = "user",
                Content = userMessage,
                Timestamp = timestamp
            },
            new CoachChatEntry
            {
                Role = "assistant",
                Content = assistantMessage,
                Timestamp = timestamp
            });
        await _db.SaveChangesAsync(ct);

        var expiredIds = await _db.CoachChatEntries
            .OrderByDescending(entry => entry.Id)
            .Skip(MaxChatHistoryMessages)
            .Select(entry => entry.Id)
            .ToListAsync(ct);
        if (expiredIds.Count > 0)
            await _db.CoachChatEntries
                .Where(entry => expiredIds.Contains(entry.Id))
                .ExecuteDeleteAsync(ct);
    }
}
