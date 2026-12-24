using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Accounts;
using Base.Ui;
using Base.Web.Notifications;

namespace Ai;

/// <summary>What one attempt to make a note came to (the worker logs the code only, never a text).</summary>
public enum NoteOutcome { Made, AiOff, NoProvider, BudgetUsedUp, Failed, Exists, NoPerson }

/// <summary>
/// Makes the morning overview and the evening look back (docs/OVERVIEW-PLAN.md). For a person who is due: the budget is looked at first (used up: no note, no push, no tool call), then today's appointments and tasks are read through the same tool path as the chat
/// (<see cref="ChatToolbox"/>) but ONLY the two read tools of Calendar and To-Do that the apps mark read-only (never a write; a missing or refused tool becomes one line in the data), the person's memory goes in only for a provider the owner marked as trusted
/// (<see cref="MemoryStore.OpenAsync"/>), the provider is asked once, the usage is booked against the person like a chat turn, the note is stored (once per person, kind and day) and ONE notification is sent whose text holds no value.
/// </summary>
public sealed class DailyNoteMaker(DailyNoteStore store, ChatToolbox toolbox, SuggestionIntake suggestions, MemoryStore memory, ProviderStore providers, ProviderRegistry registry, AiSettingsStore settings, AiUsageStore usage, BudgetReservations reservations,
    Notifier notifier, TextCatalog texts, TimeProvider time, ILogger<DailyNoteMaker> log)
{
    private static readonly TimeSpan ToolLimit = TimeSpan.FromSeconds(30);

    /// <summary>Notes that are made or tried in this process, so a failed try is not repeated every minute (a restart tries again).</summary>
    private readonly Dictionary<(Guid, string, DateOnly), DateTimeOffset> _tried = [];
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    /// <summary>One pass: every person with the switch on gets what is due. Returns how many notes were made.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var made = 0;
        foreach (var prefs in await store.OnAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            var due = DailyNoteRules.Due(prefs, await store.MadeAsync(prefs.UserId, ct), now);
            foreach (var d in due)
            {
                var key = (prefs.UserId, d.Kind, d.Day);
                if (_tried.TryGetValue(key, out var at) && now - at < RetryAfter) continue;
                _tried[key] = now;
                try { if (await MakeAsync(prefs, d, ct) == NoteOutcome.Made) made++; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) { log.LogWarning("Daily note: a note could not be made ({Type})", e.GetType().Name); }          // never the text
            }
        }
        foreach (var old in _tried.Where(t => now - t.Value > TimeSpan.FromDays(2)).Select(t => t.Key).ToList()) _tried.Remove(old);
        return made;
    }

    /// <summary>Makes one note for one person (the order of the checks is part of the rule: nothing is read and nothing is sent for a person whose switch is off or whose budget is used up).</summary>
    public async Task<NoteOutcome> MakeAsync(DailyNotePrefs prefs, DueNote due, CancellationToken ct)
    {
        if (!prefs.On) return NoteOutcome.NoPerson;
        if (await store.PersonAsync(prefs.UserId, ct) is not { } person) return NoteOutcome.NoPerson;
        var s = await settings.ReadAsync(ct);
        if (!s.Enabled) return NoteOutcome.AiOff;
        var wanted = prefs.Model ?? s.DefaultModel ?? "";
        if (!AiRules.TrySplitModel(wanted, out var providerId, out var model)) return NoteOutcome.NoProvider;
        var provider = (await registry.ActiveAsync(ct)).FirstOrDefault(p => p.Id == providerId);
        if (provider is null) return NoteOutcome.NoProvider;
        try
        {
            if (!(await provider.GetStateAsync(ct)).Ready) return NoteOutcome.NoProvider;
            if (await registry.PaidRefusedAsync(provider, model, ct)) return NoteOutcome.NoProvider;          // "Nur Gratis-Modelle": the note spends no money either
        }
        catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException) { return NoteOutcome.NoProvider; }

        var label = ChatRules.PersonLabel(prefs.UserId);
        if (await BudgetUsedUpAsync(s, label, ct)) return NoteOutcome.BudgetUsedUp;

        var zone = DailyNoteRules.ZoneOf(prefs.Zone);
        var open = await OpenAsync(prefs.UserId, person.Name, ct);
        var read = new List<(string Source, bool Foreign)>();
        var (appointments, tasks, mail) = await ReadSourcesAsync(open, due.Day, zone, due.Kind == DailyNoteRules.Morning, read, ct);
        // suggestion cards (docs/SUGGEST-PLAN.md): the note's call is offered ONLY the tool suggest (never a read, never another write), and only when the provider can use tools and the person has a tool that adds or changes something
        var write = provider.SupportsTools && open?.Client is not null ? SuggestionRules.WriteTools(open.Tools).ToList() : [];
        var suggestTool = write.Count > 0 ? SuggestionRules.ForNote(write) : null;
        // the memory: only for a trusted provider and only with the person's switch on (the same rule as a chat turn)
        var mem = await memory.OpenAsync(prefs.UserId, await providers.MemoryTrustedAsync(providerId, ct), ct);
        var input = new DailyNoteInput(due.Kind, due.Day, person.Language, appointments, tasks, mem.Block, suggestTool is not null, mail);
        var request = new AiChatRequest(model, [new AiMessage("system", DailyNoteRules.SystemPrompt(input)), new AiMessage("user", DailyNoteRules.UserPrompt(input))], null, DailyNoteRules.MaxAnswerTokens,
            suggestTool is null ? null : [new AiToolDef(suggestTool.Name, suggestTool.Description, suggestTool.SchemaJson)]);

        var estimatedIn = request.Messages.Sum(m => AiText.EstimateTokens(m.Text)) + (request.Tools?.Sum(d => AiText.EstimateTokens(d.Description) + AiText.EstimateTokens(d.SchemaJson) + 20) ?? 0);
        var reserved = estimatedIn + DailyNoteRules.MaxAnswerTokens;
        await reservations.Gate.WaitAsync(ct);
        try
        {
            if (await BudgetUsedUpAsync(s, label, ct)) return NoteOutcome.BudgetUsedUp;
            reservations.Reserve(ChatRules.AppId, label, reserved);
        }
        finally { reservations.Gate.Release(); }

        var text = new StringBuilder(); var calls = new List<AiToolCall>(); AiUsage? reported = null; var result = "ok"; long tin, tout; var watch = Stopwatch.StartNew();
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cap.CancelAfter(AiRules.MaxDuration);
        try
        {
            await foreach (var chunk in provider.ChatAsync(request, cap.Token))
            {
                if (chunk.Text is { Length: > 0 } piece && text.Length < AiRules.MaxResponseChars) text.Append(piece);
                if (chunk.ToolCall is { } call && suggestTool is not null && call.Name == SuggestionRules.ToolName && calls.Count < 32) calls.Add(call);          // no other tool is ever read from the answer
                if (chunk.Usage is { } u) reported = u;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { result = "aborted"; }
        catch (Exception e) when (e is OperationCanceledException or AiProviderException or HttpRequestException or IOException) { result = "failed"; }
        finally
        {
            (tin, tout) = AiRules.Book(reported?.InputTokens ?? 0, reported?.OutputTokens ?? 0, estimatedIn, AiText.EstimateTokens(text.ToString()) + calls.Sum(c => AiText.EstimateTokens(c.ArgumentsJson)), result == "aborted", DailyNoteRules.MaxAnswerTokens);
            try { await usage.RecordAsync(ChatRules.AppId, providerId, model, result, tin, tout, watch.ElapsedMilliseconds, label); }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "Daily note: usage could not be booked"); }
            finally { reservations.Release(ChatRules.AppId, label, reserved); }
        }
        if (result != "ok") return result == "aborted" ? throw new OperationCanceledException(ct) : NoteOutcome.Failed;
        var note = DailyNoteRules.CleanNote(text.ToString());
        if (note.Length == 0) return NoteOutcome.Failed;
        if (await store.AddAsync(prefs.UserId, due.Kind, due.Day, note, (int)Math.Min(int.MaxValue, tin + tout), CancellationToken.None) is not { } noteId) return NoteOutcome.Exists;
        if (suggestTool is not null && open is not null)
            await KeepSuggestionsAsync(prefs.UserId, open, noteId, new ChatReading([.. read.Where(r => r.Foreign).Select(r => r.Source)], [.. read.Select(r => r.Source)]), calls);

        // ONE notification, after the note is stored; its text names the kind and nothing of the note, the tap opens the overview
        var set = texts.For(person.Language);
        await notifier.SendAsync(prefs.UserId, new NotificationDraft("daily_note", Encoding.UTF8.GetString(set.Get(DailyNoteRules.PushKey(due.Kind))), "", "/", "info", "daily_note:" + due.Kind), CancellationToken.None);
        return NoteOutcome.Made;
    }

    private async Task<bool> BudgetUsedUpAsync(AiSettingsRow s, string label, CancellationToken ct) =>
        (s.PersonDayTokens is not null || s.PersonMonthTokens is not null)
        && BudgetReservations.With(await usage.PersonBudgetAsync(label, s.PersonDayTokens, s.PersonMonthTokens, ct), reservations.ReservedForPerson(label)).Exceeded is not null;

    // ---- the sources ----

    /// <summary>The tool a source needs: a read tool of an app with this name behind its prefix. A tool that is not marked read-only by its app is never taken, and no other tool is ever offered to <see cref="ChatToolbox.CallAsync"/> here.</summary>
    public static ChatTool? Pick(IEnumerable<ChatTool> tools, string name) =>
        tools.FirstOrDefault(t => t.ReadOnly && McpRules.SplitAppTool(t.Name) is { } split && split.Tool == name);

    /// <summary>Mail's digest: the read-only <c>digest</c> of the app whose prefix is <c>mail_</c> (its id at JulOS), never a <c>digest</c> of another app.</summary>
    public static ChatTool? PickMail(IEnumerable<ChatTool> tools) =>
        Pick(tools.Where(t => McpRules.SplitAppTool(t.Name) is { } split && split.Prefix == DailyNoteRules.MailPrefix), DailyNoteRules.MailTool);

    /// <summary>The tools of the person's agent, the same path as the chat (null when they could not be opened: the sources then say so in one line and no card is offered).</summary>
    private async Task<ChatToolSet?> OpenAsync(Guid userId, string person, CancellationToken ct)
    {
        try { return await toolbox.OpenAsync(userId, person, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Daily note: the tools could not be opened ({Type})", e.GetType().Name);
            return null;
        }
    }

    /// <summary>The cards the note's model proposed: at most <see cref="SuggestionRules.MaxPerSource"/>, each checked against the person's FULL set of tools (not the two read tools the note itself uses) and refused when the app calls the tool dangerous. A refused one is simply not a card.</summary>
    private async Task KeepSuggestionsAsync(Guid userId, ChatToolSet open, Guid note, ChatReading origin, List<AiToolCall> calls)
    {
        var kept = 0;
        foreach (var call in calls)
        {
            if (kept >= SuggestionRules.MaxPerSource) break;
            try
            {
                var (draft, _) = await suggestions.PrepareAsync(userId, open, call.ArgumentsJson, CancellationToken.None);
                if (draft is not null && await suggestions.KeepAsync(userId, SuggestionRules.Note, note, null, draft, origin, CancellationToken.None) is not null) kept++;
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Daily note: a suggestion could not be checked ({Type})", e.GetType().Name); }
        }
    }

    private async Task<(string Appointments, string Tasks, string? Mail)> ReadSourcesAsync(ChatToolSet? open, DateOnly day, TimeZoneInfo zone, bool morning, List<(string Source, bool Foreign)> read, CancellationToken ct)
    {
        if (open is null) return (DailyNoteRules.Missing("Calendar", "no tools"), DailyNoteRules.Missing("To-Do", "no tools"), null);
        var calendar = Pick(open.Tools, DailyNoteRules.CalendarTool); var todo = Pick(open.Tools, DailyNoteRules.TasksTool);
        // the set the calls go through holds only these (two, and Mail's digest in the morning): a name that is not in it is refused by the toolbox as unknown_tool
        // Mail's digest only for the morning note, and only when the person has such a read-only tool (otherwise Mail stays null: no line, no mention)
        var mail = morning ? PickMail(open.Tools) : null;
        var allowed = new[] { calendar, todo, mail }.OfType<ChatTool>().ToList();
        var set = new ChatToolSet(open.Client, allowed, AiToolNames.Map(allowed.Select(t => t.Name)), open.Off);
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var end = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        var calendarArgs = JsonSerializer.Serialize(new { from = Iso(start), to = Iso(end) });
        var todoArgs = JsonSerializer.Serialize(new { day = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        var appointments = await ReadAsync(set, calendar, "Calendar", calendarArgs, open.Off, read, ct);
        var tasks = await ReadAsync(set, todo, "To-Do", todoArgs, open.Off, read, ct);
        return (appointments, tasks, mail is null ? null : await ReadAsync(set, mail, "Mail", "{}", open.Off, read, ct));
    }

    private static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private async Task<string> ReadAsync(ChatToolSet set, ChatTool? tool, string what, string args, string? off, List<(string Source, bool Foreign)> read, CancellationToken ct)
    {
        if (tool is null) return DailyNoteRules.Missing(what, off ?? "no such read tool");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ToolLimit);
        try
        {
            var r = await toolbox.CallAsync(set, tool.Name, args, new NoWait(cts), cts.Token);
            if (r.State != "ok") return DailyNoteRules.Missing(what, r.State);
            read.Add((r.Entry ?? ChatRules.Source(tool.Name), ChatToolbox.ForeignRead(set, tool.Name) is not null));
            return r.Text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return DailyNoteRules.Missing(what, "too slow or waiting for an approval"); }
    }

    /// <summary>A read never waits for a person's yes: should a tool ask for one anyway, the call is cancelled.</summary>
    private sealed class NoWait(CancellationTokenSource cts) : IMcpProgress
    {
        public ValueTask ReportAsync(string message, CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask WaitingAsync(Guid request, CancellationToken ct) { cts.Cancel(); return ValueTask.CompletedTask; }
    }
}
