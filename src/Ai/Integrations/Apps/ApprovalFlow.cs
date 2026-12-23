using System.Text.Json;

namespace Ai.Integrations;

/// <summary>Where a long call tells the agent it is still alive (MCP progress notifications). Null when the client sent no progress token or cannot read a stream.</summary>
public interface IMcpProgress
{
    ValueTask ReportAsync(string message, CancellationToken ct);

    /// <summary>The request for the person's approval was made and the call now waits for it (the id JulOS gave it). The door of the agents does not use it (its notices carry the id in their text); the chat tells its person at once.</summary>
    ValueTask WaitingAsync(Guid request, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>The times of the waiting (the tests make them short). <see cref="PollSeconds"/> is the long poll at JulOS (25 at most), <see cref="Gap"/> the pause when JulOS answered at once without a change, <see cref="ProgressEvery"/> how often the agent hears
/// from the call (at least every 60 seconds, MCP progress), <see cref="Silent"/> how long a waiting request may go without its call's heartbeat before it counts as gone (the app restarted), <see cref="GiveUpAfter"/> how long JulOS may be unreachable inside a wait.</summary>
public sealed class ApprovalTiming
{
    public int PollSeconds { get; set; } = 25;
    public TimeSpan Gap { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan ProgressEvery { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan Silent { get; set; } = TimeSpan.FromSeconds(90);
    public TimeSpan GiveUpAfter { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan WorkerEvery { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan TakingStale { get; set; } = TimeSpan.FromMinutes(20);

    /// <summary>How long a caller without a progress channel waits before it is answered <c>approval_open</c>: such a client cannot be kept alive and would cut the connection by itself.</summary>
    public TimeSpan ShortCall { get; set; } = TimeSpan.FromSeconds(50);

    /// <summary>How long a request for the person's yes may wait, counted from the moment it was made (<see cref="ApprovalFlow.RequestLife"/>; the tests make it short).</summary>
    public TimeSpan RequestLife { get; set; } = ApprovalFlow.RequestLife;
}

/// <summary>
/// What the base's tool door answered when it refused a write: <see cref="Code"/> <c>approval_needed</c> or <c>step_up_needed</c> and what the app said it would do (<see cref="Preview"/>, text, relayed and unchecked).
/// </summary>
public sealed record ApprovalRefusal(string Code, string? Preview);

/// <summary>
/// The approval of a write by a person (JulOS docs/TOOL-STATEMENTS.md, part 6; docs/MCP.md). The base's tool door refused a write with <c>approval_needed</c> (or <c>step_up_needed</c>), or this app did not send it at all because the chat read text of strangers (<see cref="AppSource.CallAsync"/>); now this app
/// <list type="number">
/// <item>asks JulOS to propose the request to the person (<see cref="JulosStatements.ProposeAsync"/>: JulOS hashes and seals the values; this app keeps none) and writes <c>approval_waiting</c>;</item>
/// <item>WAITS INSIDE THE CALL until the person answers (a long poll of at most 25 seconds at a time; the request expires <see cref="RequestLife"/> after it was made, decision D-2 of 15 Dec: it is then ended at JulOS and nothing runs), telling the agent with a progress notice at least every 60 seconds;</item>
/// <item>on <b>Allow</b> asks for the statement for the approved request with the SAME arguments, calls the app (once; never again after an unclear failure) and tells JulOS the end (<c>end</c>) with a short code, never an answer;</item>
/// <item>on <b>Deny</b> (or any other end) answers the agent that nothing was done;</item>
/// <item>when the agent's call ends first (stopped, closed, timed out) says <c>gone</c> to JulOS: <see cref="ApprovalWorker"/> then runs the request when the person allows it later;</item>
/// <item>when this app begins to stop, the waiting call ends the same way and is answered at once with <c>approval_open</c> and the id (a run that was already allowed is finished when it ends in time); a caller without a progress channel gets the same answer after <see cref="ApprovalTiming.ShortCall"/>.</item>
/// </list>
/// A dangerous tool that was proposed as routine is refused by the app with <c>step_up_needed</c> after the approval; the request is then proposed again as dangerous (once), so the person approves it with the second factor. The agent never sees the values of
/// any of this in the history: the codes are <c>approval_waiting</c>, <c>approval_denied</c>, <c>approval_done</c>, <c>approval_gone</c>, <c>approval_ended</c>, <c>approval_expired</c>.
/// </summary>
public sealed class ApprovalFlow(JulosStatements julos, McpApprovalStore store, McpRunGate gate, McpAuditStore audit, ChatMarks marks, ApprovalTiming timing, TimeProvider time, IHostApplicationLifetime host, ILogger<ApprovalFlow> log)
{
    public const string NeedsApproval = "approval_needed", NeedsStepUp = "step_up_needed";
    private const int MaxPreview = 4000, MaxProposedBytes = 8 * 1024;

    /// <summary>
    /// How long a request for the person's yes may wait (D-2, the owner's choice of 15 Dec): 24 hours after it was made. A yes given later would run the values of back then on a mail or a booking that may no longer fit. An expired request is ended at JulOS
    /// (code <see cref="ExpiredCode"/>, the way a cancelled one is) and nothing runs; the waiting call, the worker and a suggestion card waiting at JulOS all use this one value.
    /// </summary>
    public static readonly TimeSpan RequestLife = TimeSpan.FromHours(24);

    /// <summary>The code JulOS is told when a request expired, and the history line and result code of the agent.</summary>
    public const string ExpiredCode = "expired";

    /// <summary>The answer of a call that ends before the person answered, while it can still be heard (the app is stopping): the request stays open and a later Allow runs it.</summary>
    public const string OpenCode = "approval_open";

    private static SourceReply StillOpen(Guid request) =>
        Said(OpenCode, $"The request {request} is still open: the person can still allow it and it then runs by itself. Do not call the tool again; ask {McpRules.ApprovalWaitTool} with this id.", OpenCode);

    /// <summary>The answer for a request another caller is carrying out right now: never "nothing was done" about it.</summary>
    public const string RunningCode = "approval_running";

    private static SourceReply Running(Guid request) =>
        Said(RunningCode, $"The person allowed it and it is being carried out right now by another call. Do not call the tool again; ask {McpRules.ApprovalWaitTool} with id {request}.", RunningCode);

    // the two ends of a run that another caller did: said as this app's words (their result codes are not approval_done, so nothing is taken for the app's answer)
    private static SourceReply DoneElsewhere() =>
        Said("approval_done", "The person allowed it and it was done, by another call. Do not call the tool again.", "approval_ended");

    private static SourceReply NotKnown() =>
        Said("approval_unclear", "The person allowed it, and it is not known whether the change was made. Look at the app before you try again.", "approval_unclear");

    /// <summary>How long telling JulOS "gone" may take while the app is stopping (Docker kills after 10 seconds; a worker tells it later when this is not enough).</summary>
    private static readonly TimeSpan StoppingLimit = TimeSpan.FromSeconds(2);

    /// <summary>Whether a request made at <paramref name="madeAt"/> is past its life at <paramref name="now"/>. Pure.</summary>
    public static bool IsExpired(DateTimeOffset madeAt, DateTimeOffset now, TimeSpan life) => now - madeAt >= life;

    /// <summary>Whether the app's answer is the refusal that asks for a person (a tool result with <c>isError</c>, whose text is JSON with <c>error</c> <c>approval_needed</c> or <c>step_up_needed</c>), and its preview. Pure.</summary>
    public static ApprovalRefusal? RefusalOf(SourceReply reply)
    {
        if (reply is not { Reached: true, Result: { ValueKind: JsonValueKind.Object } result } || !result.TryGetProperty("isError", out var ie) || ie.ValueKind != JsonValueKind.True) return null;
        if (!result.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array || content.GetArrayLength() == 0) return null;
        var first = content[0];
        if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) return null;
        try
        {
            using var doc = JsonDocument.Parse(t.GetString()!);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("error", out var e) || e.ValueKind != JsonValueKind.String || e.GetString() is not { } code || code is not (NeedsApproval or NeedsStepUp)) return null;
            var preview = doc.RootElement.TryGetProperty("preview", out var p) ? p.GetRawText() : null;
            return new ApprovalRefusal(code, preview is { Length: > MaxPreview } ? preview[..MaxPreview] : preview);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A tool result that says an error to the agent in the shape the base's door uses: <c>isError</c> and a JSON text with <c>error</c> and <c>message</c>.</summary>
    public static SourceReply Said(string code, string message, string resultCode)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            using var text = new MemoryStream();
            using (var tw = new Utf8JsonWriter(text)) { tw.WriteStartObject(); tw.WriteString("error", code); tw.WriteString("message", message); tw.WriteEndObject(); }
            w.WriteStartObject();
            w.WriteStartArray("content"); w.WriteStartObject(); w.WriteString("type", "text"); w.WriteString("text", System.Text.Encoding.UTF8.GetString(text.ToArray())); w.WriteEndObject(); w.WriteEndArray();
            w.WriteBoolean("isError", true);
            w.WriteEndObject();
        }
        return new SourceReply(JsonDocument.Parse(ms.ToArray()).RootElement.Clone(), null, resultCode, true);
    }

    /// <summary>The history line of a change that was sent without an approval and whose end is not known.</summary>
    public Task UnclearLineAsync(string client, string tool) => Line(client, tool, "approval_unclear");

    private async Task Line(string client, string tool, string code)
    {
        try { await audit.AddAsync(client, tool, code, CancellationToken.None); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "Approvals: the history could not be written"); }
    }

    /// <summary>The outcome that stands for a state of JulOS that ended a request, or null when the state says nothing about it (<c>used</c>: somebody is running it). Pure.</summary>
    public static string? OutcomeOf(string? state) => state switch { "denied" => "denied", "expired" => "expired", "done" => "done", "failed" => "unclear", "used" or "waiting" or "approved" => null, _ => "ended" };

    /// <summary>The outcome of a run by the short end code JulOS was told. Pure.</summary>
    public static string OutcomeOfRun(string endCode) => endCode switch { "ok" => "done", "unclear" => "unclear", "is_error" or "source_error" => "failed", _ => "ended" };

    /// <summary>Keeps how a request ended. A failure to write it never changes what happened or what the agent is told.</summary>
    private async Task Ended(Guid id, McpClient client, string tool, string? outcome)
    {
        if (outcome is null) return;
        try { await store.RecordOutcomeAsync(id, client.Id, tool, outcome, CancellationToken.None); }
        catch (Npgsql.NpgsqlException e) { log.LogError(e, "Approvals: the outcome could not be written"); }
    }

    /// <summary>A plain sentence for the refusals of a proposal the caller can do something about (JulOS docs/TOOL-STATEMENTS.md, part 3), or null. The limits are JulOS's own and change with it, so no number is said.</summary>
    private static string? WhyNotProposed(string code, JsonElement arguments) => code switch
    {
        "bad_args" when arguments.ValueKind != JsonValueKind.Undefined && System.Text.Encoding.UTF8.GetByteCount(arguments.GetRawText()) > MaxProposedBytes => "This call is too large to be approved. Make it smaller.",
        "request_too_large" => "This call is too large to be approved. Make it smaller.",
        "too_many_waiting" => "Too many requests of this client are open, or too many new ones were made in the last hour. Wait, or ask the person to answer the open ones.",
        "rate_limited" => "Too many calls at once: try again in a minute.",
        _ => null,
    };

    // ---- inside the agent's call ----

    public async Task<SourceReply> RunAsync(IAppCaller app, McpClient client, Guid user, Guid sub, AppRef target, string tool, string shownName, JsonElement arguments, ApprovalRefusal refusal, string listed, bool goesOut, IReadOnlyList<string> pushed, IMcpProgress? progress, CancellationToken ct)
    {
        var who = ToolClient.Of(client);
        using var shortCall = new CancellationTokenSource(progress is null ? timing.ShortCall : Timeout.InfiniteTimeSpan, time);          // counted from the start of the call, over both attempts
        var danger = refusal.Code == NeedsStepUp ? "dangerous" : listed;          // what the app's list says (the caller read it), and the app's own word on top
        for (var attempt = 0; attempt < 2; attempt++)
        {
            // nothing is proposed for a client that was blocked, expired or switched off meanwhile, or whose person changed (the person would be asked for what cannot run)
            if (await gate.CheckAsync(client.Id, user, CancellationToken.None) is null)
            {
                await Line(client.Name, shownName, "approval_ended");
                return Said("approval_ended", "This access may not ask for it any more. Nothing was done.", "approval_ended");
            }
            var reason = await marks.ReasonAsync(user, (await marks.ReadingAsync(MarkScope.Of(client), CancellationToken.None)).With(pushed), CancellationToken.None);          // where the push came from
            var proposed = await julos.ProposeAsync(who, sub, target.Origin, tool, null, danger, arguments, refusal.Preview, CancellationToken.None, reason: reason, goesOut: goesOut);          // once started it is finished: the request is then known here, whatever the agent does
            if (!proposed.Ok)
            {
                if (proposed.Code == JulosCodes.Unavailable) return SourceReply.Unavailable;
                if (WhyNotProposed(proposed.Code!, arguments) is not { } why) return SourceReply.Refusal(proposed.Code!);
                await Line(client.Name, shownName, "approval_ended");
                return Said(proposed.Code!, why + " Nothing was done.", "approval_ended");
            }
            var id = proposed.Value!.Id;
            await store.AddAsync(id, client, user, target.Origin, tool, CancellationToken.None);
            var row = await store.GetAsync(id, CancellationToken.None);
            var madeAt = row?.CreatedAt ?? time.GetUtcNow();          // the row keeps the first time, also for a request that is asked again
            if (row is { State: "expiring" or "expired" }) madeAt = DateTimeOffset.MinValue;          // an id that expired here never runs here again, whatever JulOS says: it ends as expired at once
            await Line(client.Name, shownName, "approval_waiting");
            if (progress is not null) await progress.WaitingAsync(id, ct);

            ProposalState? state;
            using var leave = CancellationTokenSource.CreateLinkedTokenSource(ct, host.ApplicationStopping, shortCall.Token);
            try { state = await WaitAsync(who, id, madeAt, progress, ct, leave.Token); }
            catch (OperationCanceledException) when (leave.IsCancellationRequested)
            {
                // the wait ends before the person answered: the request is "gone" and a later Allow still runs it (the worker). An agent that stopped waiting is not there to hear it; one that still listens (the app is stopping, or the time of a caller without a progress channel is up) is told the request is still open.
                await GoneAsync(who, id);
                await Line(client.Name, shownName, "approval_gone");
                if (ct.IsCancellationRequested) throw;
                return StillOpen(id);
            }
            if (state is null) { await GoneAsync(who, id); await Line(client.Name, shownName, "approval_gone"); return StillOpen(id); }          // JulOS was away too long: the request stays open, the worker looks after it
            if (state.State == ExpiredCode)
            {
                // too old: ended at JulOS like a cancelled one, nothing is run. When JulOS did not take the end the row stays as a mark (the worker tells it again), so a re-ask with the same id runs nothing here
                var ended = false;
                try { var answer = await julos.EndAsync(who, id, ExpiredCode, CancellationToken.None); ended = answer.Ok || answer.Status == 404; }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Approvals: the end of an expired request could not be told ({Type})", e.GetType().Name); }
                await Ended(id, client, shownName, "expired");
                if (ended) await store.RemoveAsync(id, CancellationToken.None); else await store.MarkExpiringAsync(id, CancellationToken.None);
                await Line(client.Name, shownName, "approval_expired");
                return Said("approval_expired", "The request expired: nobody answered within 24 hours. Nothing was done; ask again if it is still needed.", "approval_expired");
            }
            if (state.State == "used") return Running(id);          // somebody is carrying it out: the row is theirs and nothing is known to have ended
            if (state.State is "done" or "failed")
            {
                await Ended(id, client, shownName, OutcomeOf(state.State));
                await store.RemoveUnlessTakingAsync(id, CancellationToken.None);
                return state.State == "done" ? DoneElsewhere() : NotKnown();
            }
            if (state.State != "approved")
            {
                await Ended(id, client, shownName, OutcomeOf(state.State));
                await store.RemoveAsync(id, CancellationToken.None);
                var denied = state.State == "denied";
                await Line(client.Name, shownName, denied ? "approval_denied" : "approval_ended");
                return Said(denied ? "approval_denied" : "approval_ended", denied ? "The person did not allow this. Nothing was done." : "The request ended without an approval (" + state.State + "). Nothing was done.", denied ? "approval_denied" : "approval_ended");
            }

            // the person allowed it. ONE runner only: the call takes the row (waiting to taking) before it does anything; when the worker, a cancel or another call has it, nothing is run here and JulOS is not told anything
            if (!await store.ClaimAsync(id, CancellationToken.None)) return await ElsewhereAsync(id, client, shownName);
            // the person allowed it some time ago: the client, the person and the switch of the door are looked at again NOW; when anything changed the request is ended at JulOS and nothing is run
            if (await gate.CheckAsync(client.Id, user, CancellationToken.None) is not { } now)
            {
                await julos.EndAsync(who, id, "client_blocked", CancellationToken.None);
                await Ended(id, client, shownName, "ended");
                await store.RemoveAsync(id, CancellationToken.None);
                await Line(client.Name, shownName, "approval_ended");
                return Said("approval_ended", "This access may not run it any more. Nothing was done.", "approval_ended");
            }
            // from here the call is not cut short by the agent going away (a write must not be half done), and nothing is repeated
            SourceReply reply;
            var unclear = false;
            try { reply = await app.CallOnceAsync(who, now.Sub, target.Origin, tool, arguments, id, CancellationToken.None, goesOut); unclear = reply.Unclear; }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Approvals: a call after the approval failed ({Type})", e.GetType().Name); reply = SourceReply.NoAnswer; unclear = true; }
            if (reply.Refused == "approval_not_usable") return await NotUsableAsync(who, id, client, shownName);
            var again = !unclear && attempt == 0 && ApprovalFlow.RefusalOf(reply) is { Code: NeedsStepUp } step ? step : null;
            // what happens now must never turn a write that was done into a failure: the bookkeeping may fail, the answer is the answer of the app
            try
            {
                await julos.EndAsync(who, id, again is not null ? "step_up_needed" : ApprovedRun.EndCode(reply), CancellationToken.None);
                if (again is null) await Ended(id, client, shownName, OutcomeOfRun(unclear ? "unclear" : ApprovedRun.EndCode(reply)));
                await store.RemoveAsync(id, CancellationToken.None);
                if (again is null) await Line(client.Name, shownName, unclear ? "approval_unclear" : "approval_done");
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError("Approvals: the end of a request could not be written ({Type})", e.GetType().Name); }
            if (unclear) return Said("approval_unclear", "It is not known whether the change was made (no answer came). It was not repeated: look at the app before you try again.", "approval_unclear");
            if (again is null) return new SourceReply(reply.Result, reply.Error, "approval_done", reply.Reached, reply.Refused);
            danger = "dangerous"; refusal = again;
            await Line(client.Name, shownName, "approval_waiting");       // asked again, with the second factor this time
        }
        await Line(client.Name, shownName, "approval_ended");
        return Said("approval_ended", "The request could not be approved. Nothing was done.", "approval_ended");
    }

    /// <summary>
    /// The row of an allowed request is not this call's: the worker, a cancel or another call has it. What is said is only what is known: how it ended when that is written, that nothing runs when it was cancelled or expired, else that somebody is carrying it out.
    /// </summary>
    private async Task<SourceReply> ElsewhereAsync(Guid id, McpClient client, string shownName)
    {
        var none = CancellationToken.None;
        var row = await store.GetAsync(id, none);          // read BEFORE the outcome: whoever removes the row has written the outcome first
        var outcome = await store.OutcomeAsync(client.Id, id, none);
        if (outcome?.Outcome == "done") return DoneElsewhere();
        if (outcome?.Outcome == "failed") return Said("approval_unclear", "The person allowed it, another call sent it to the app, and the app answered with an error. Look at the app before you try again.", "approval_unclear");
        if (outcome?.Outcome == "unclear" || outcome is null && row is null) return NotKnown();
        if (outcome is null && row!.State is not ("cancel" or "expiring" or "expired")) return Running(id);
        await Line(client.Name, shownName, "approval_ended");
        return Said("approval_ended", "The request ended without being carried out. Nothing was done.", "approval_ended");
    }

    /// <summary>
    /// JulOS refused the statement for the approved request: somebody else used it up, or it ended. This call holds the row. While JulOS says "used" the row stays (the worker settles one that is never finished as unclear); else it goes with the end JulOS names.
    /// </summary>
    private async Task<SourceReply> NotUsableAsync(ToolClient who, Guid id, McpClient client, string shownName)
    {
        try
        {
            var answer = await julos.StateAsync(who, id, 0, CancellationToken.None);
            var state = answer.Ok ? answer.Value!.State : answer.Status == 404 ? "cancelled" : null;
            if (state == "used") return Running(id);
            var ran = state is not ("denied" or "expired" or "cancelled");          // anything else may have run
            await Ended(id, client, shownName, state == "done" ? "done" : ran ? "unclear" : OutcomeOf(state));
            await store.RemoveAsync(id, CancellationToken.None);
            if (state == "done") return DoneElsewhere();
            if (ran) return NotKnown();
            await Line(client.Name, shownName, "approval_ended");
            return Said("approval_ended", "The request ended without an approval (" + state + "). Nothing was done.", "approval_ended");
        }
        catch (Npgsql.NpgsqlException e)
        {
            log.LogError(e, "Approvals: the row could not be removed");
            return NotKnown();
        }
    }

    /// <summary>
    /// Waits until the person answered: long polls of JulOS, a progress notice and the heartbeat at every turn. Null when JulOS could not be reached for <see cref="ApprovalTiming.GiveUpAfter"/> in a row (the request stays; the worker finds it again).
    /// The state is the answer of JulOS: <c>approved</c> or one that ended it. Cancelled (<paramref name="ct"/>): the call of the agent ended or the wait has to end; the progress notices go out with the token of the call (<paramref name="call"/>).
    /// </summary>
    private async Task<ProposalState?> WaitAsync(ToolClient who, Guid id, DateTimeOffset madeAt, IMcpProgress? progress, CancellationToken call, CancellationToken ct)
    {
        var lastReport = time.GetUtcNow();
        DateTimeOffset? failingSince = null;
        var turn = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var started = time.GetUtcNow();
            if (IsExpired(madeAt, started, timing.RequestLife)) return new ProposalState(ExpiredCode, false, null);          // 24 hours without an answer
            var answer = await julos.StateAsync(who, id, timing.PollSeconds, ct);
            await store.BeatAsync(id, CancellationToken.None);
            if (answer.Ok)
            {
                failingSince = null;
                // a yes that comes after the life is no yes: the check is made again at the moment the answer is read, so a late Allow never runs
                if (answer.Value!.State == "approved" && IsExpired(madeAt, time.GetUtcNow(), timing.RequestLife)) return new ProposalState(ExpiredCode, false, null);
                if (answer.Value!.State != "waiting") return answer.Value;
            }
            else
            {
                if (answer.Status == 404) return new ProposalState("cancelled", false, null);          // JulOS does not know it any more
                failingSince ??= started;
                if (time.GetUtcNow() - failingSince > timing.GiveUpAfter) return null;
            }
            if (progress is not null && time.GetUtcNow() - lastReport >= timing.ProgressEvery)
            {
                lastReport = time.GetUtcNow();
                await progress.ReportAsync($"Waiting for the person to answer request {id} ({++turn})", call);
            }
            if (time.GetUtcNow() - started < timing.Gap) await Task.Delay(timing.Gap, time, ct);          // JulOS answered at once: never hammer it
        }
    }

    /// <summary>Marks the request gone and tells JulOS (best effort: a worker tells it later when this fails).</summary>
    private async Task GoneAsync(ToolClient who, Guid id)
    {
        await store.MarkGoneAsync(id, CancellationToken.None);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stopping = host.ApplicationStopping.Register(() => limit.CancelAfter(StoppingLimit));          // at once when the app is already stopping
        try
        {
            if ((await julos.GoneAsync(who, id, limit.Token)).Ok) await store.ToldGoneAsync(id, CancellationToken.None);
        }
        catch (OperationCanceledException) { }
    }

    // ---- ai.approval_wait ----

    /// <summary>
    /// The tool of this door for an agent that cannot hold a call open: waits up to <paramref name="minutes"/> (1 to 10) for the request and says how it stands. <paramref name="id"/> is a request of this client (another one is "unknown"); without an id the newest of the client,
    /// open or ended. A request that ended is said with its outcome and one plain sentence (kept 24 hours, <c>mcp_outcomes</c>). The answer never holds a value or the app's answer.
    /// </summary>
    public async Task<SourceReply> WaitToolAsync(McpClient client, string? id, int minutes, IMcpProgress? progress, CancellationToken ct)
    {
        var who = ToolClient.Of(client);
        Guid request;
        if (id is null)
        {
            var open = await store.NewestOfClientAsync(client.Id, ct);
            var ended = await store.NewestOutcomeAsync(client.Id, ct);
            if (open is null && ended is null) return Said("unknown_request", "This client has no request.", "ok");
            request = ended is null || open is not null && open.CreatedAt > ended.At ? open!.Id : ended.Id;
        }
        else if (!Guid.TryParse(id, out request)) return Said("invalid_arguments", "id is not a request id.", "ok");
        var until = time.GetUtcNow().AddMinutes(Math.Clamp(minutes, 1, McpRules.MaxWaitMinutes));
        if (progress is null && until > time.GetUtcNow() + timing.ShortCall) until = time.GetUtcNow() + timing.ShortCall;          // answered with the state before its connection is cut
        var lastReport = time.GetUtcNow();
        var turn = 0;
        var known = false;          // whether JulOS or this app said the request is this client's
        using var leave = CancellationTokenSource.CreateLinkedTokenSource(ct, host.ApplicationStopping);
        try
        {
            while (true)
            {
                var started = time.GetUtcNow();
                var row = await store.GetAsync(request, leave.Token);          // read BEFORE the outcome: whoever removes the row has written the outcome first
                if (await store.OutcomeAsync(client.Id, request, leave.Token) is { } outcome) return Outcome(outcome);
                if (row is not null && row.ClientId != client.Id) return Said("unknown_request", "This client has no such request.", "ok");
                var left = (int)Math.Clamp((until - started).TotalSeconds, 0, timing.PollSeconds);
                var answer = await julos.StateAsync(who, request, left, leave.Token);
                known |= answer.Ok || row is not null;
                if (!answer.Ok && answer.Status == 404)
                    return await store.OutcomeAsync(client.Id, request, leave.Token) is { } late ? Outcome(late) : Said("unknown_request", "JulOS does not know this request for this client.", "ok");
                // while this app still carries the request (it waits, its caller left, or it is being run) the answer waits for how it ends, not only for JulOS's yes
                var carried = row is { State: "waiting" or "gone" or "taking" };
                if (answer.Ok && (answer.Value!.State != "waiting" && !carried || time.GetUtcNow() >= until))
                    return await store.OutcomeAsync(client.Id, request, leave.Token) is { } now ? Outcome(now) : State(request, answer.Value);
                if (!answer.Ok && time.GetUtcNow() >= until) return Said("source_unavailable", "JulOS could not be reached.", "source_unavailable");
                if (progress is not null && time.GetUtcNow() - lastReport >= timing.ProgressEvery) { lastReport = time.GetUtcNow(); await progress.ReportAsync($"Waiting for the person to answer request {request} ({++turn})", ct); }
                if (time.GetUtcNow() - started < timing.Gap) await Task.Delay(timing.Gap, time, leave.Token);
                leave.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && host.ApplicationStopping.IsCancellationRequested)
        {
            // an unknown id is never called open: without an answer of JulOS only a row of this client counts
            if (await store.OutcomeAsync(client.Id, request, CancellationToken.None) is { } done) return Outcome(done);
            return known || await store.GetAsync(request, CancellationToken.None) is { } row && row.ClientId == client.Id
                ? StillOpen(request) : Said("source_unavailable", "The app is stopping. Ask again in a moment.", "source_unavailable");
        }
    }

    /// <summary>The answer for a request that is not finished: its state at JulOS and one plain sentence.</summary>
    private static SourceReply State(Guid request, ProposalState state)
    {
        var safe = Safe(state.State);
        var said = safe switch
        {
            "waiting" => "The request is still open: the person can still allow it and it then runs by itself.",
            "approved" or "used" => "The person allowed it; it is not finished yet.",
            "denied" => "The person did not allow it. Nothing was done.",
            "done" => "It was done.",
            _ => "The request ended.",
        };
        return Text($$"""{"id":"{{request}}","state":"{{safe}}","gone":{{(state.Gone ? "true" : "false")}},"message":"{{said}}"}""");
    }

    private static SourceReply Outcome(McpOutcome o)
    {
        var said = o.Outcome switch
        {
            "done" => "It was done.",
            "denied" => "The person did not allow it. Nothing was done.",
            "expired" => "It expired before it was run. Nothing was done.",
            "failed" => "It was sent to the app, and the app answered with an error: look at the app before trying again.",
            "unclear" => "It is not known whether it was done: look at the app before trying again.",
            _ => "The request ended without being carried out.",
        };
        var name = new string([.. o.Tool.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-').Take(128)]);
        return Text($$"""{"id":"{{o.Id}}","state":"{{o.Outcome}}","tool":"{{name}}","message":"{{said}}"}""");
    }

    private static string Safe(string state) => new([.. state.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(32)]);

    private static SourceReply Text(string json)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartArray("content"); w.WriteStartObject(); w.WriteString("type", "text"); w.WriteString("text", json); w.WriteEndObject(); w.WriteEndArray();
            w.WriteBoolean("isError", false);
            w.WriteEndObject();
        }
        return new SourceReply(JsonDocument.Parse(ms.ToArray()).RootElement.Clone(), null, "ok", true);
    }
}
