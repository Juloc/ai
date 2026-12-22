using System.Text;
using Base.Ui;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

// The services of the memory (docs/MEMORY-PLAN.md). Permission ai.chat, and EVERY statement names the person (user_id = the caller, DATA-03): the line of another person is the same answer as a line that is not there (404).
// An administrator has no way in either: there is no service that takes a person's id.

public sealed record MemoryView(bool Use, IReadOnlyList<MemoryLine> Lines);
public sealed record MemoryInput(string Kind, string Text);
public sealed record MemoryEdit(Guid Id, string Text);
/// <summary>A proposal card of a chat: the chat and the message of the tool step.</summary>
public sealed record MemoryProposalRef(Guid Chat, Guid Message);

internal static class MemorySql
{
    public const string Columns = "m.id, m.kind, m.text, c.title, m.from_chat, m.created_at";

    public static MemoryLine Read(Npgsql.NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4), r.GetFieldValue<DateTimeOffset>(5));

    /// <summary>The input of a line is valid: a known kind and a clean text of 1 to 300 characters (the failure names the field).</summary>
    public static Error? Check(string kind, string text)
    {
        var v = new Validator();
        if (!MemoryRules.KindOk(kind)) v.Fail("kind", Validator.NotValid);
        if (!MemoryRules.TextOk(MemoryRules.Clean(text))) v.Fail("text", Validator.NotValid);
        return v.Error;
    }

    /// <summary>The time as PostgreSQL keeps it (microseconds), so the same value finds the rows again.</summary>
    public static DateTimeOffset Micro(DateTimeOffset t) => new(t.UtcTicks / 10 * 10, TimeSpan.Zero);

    public static long ToMicro(DateTimeOffset t) => (t.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;

    public static DateTimeOffset FromMicro(long micro) => DateTimeOffset.UnixEpoch.AddTicks(micro * 10);
}

/// <summary>The person's own lines (the live ones, kinds in order) and their switch. Not the lines of anybody else.</summary>
[NoTool("it shows what the AI keeps about a person")]
public sealed class ReadMemory : Service<None, MemoryView>
{
    public override ServiceInfo Info => new(Op.Read, "ai.chat");

    protected override async ValueTask<Result<MemoryView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var prefs = batch.Add("select use_in_chats from memory_prefs where user_id = $1", r => r.GetBoolean(0), c.UserId);
        var lines = batch.Add($"select {MemorySql.Columns} from memories m left join chat_conversations c on c.id = m.source and c.user_id = m.user_id where m.user_id = $1 and m.deleted_at is null order by {MemoryRules.KindOrderSql}, m.created_at, m.id limit 500",
            r => MemorySql.Read(r), c.UserId);
        await batch.RunAsync(c.Ct);
        return new MemoryView(prefs.Items.Count == 0 || prefs.Items[0], lines.Items);
    }
}

/// <summary>A line the person wrote by hand (the "+ Neu" dialog): kind and one sentence. Returns its id.</summary>
[NoTool("it writes a line of the memory of a person")]
public sealed class AddMemory : Service<MemoryInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");
    protected override Error? Validate(MemoryInput input) => MemorySql.Check(input.Kind, input.Text);

    protected override async ValueTask<Result<Guid>> Run(Call<MemoryInput> c)
    {
        var id = Ids.New();
        await c.Tx.ExecAsync("insert into memories (id, user_id, kind, text) values ($1, $2, $3, $4)", c.Ct, id, c.UserId, c.In.Kind, MemoryRules.Clean(c.In.Text));
        return id;
    }
}

/// <summary>Changes the text of one line (one value, in place). The old text is kept once, for the Undo (<see cref="RevertMemory"/>).</summary>
[NoTool("it changes a line of the memory of a person")]
public sealed class EditMemory : Service<MemoryEdit, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override Error? Validate(MemoryEdit input)
    {
        var v = new Validator();
        if (!MemoryRules.TextOk(MemoryRules.Clean(input.Text))) v.Fail("text", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<MemoryEdit> c) =>
        await c.Tx.ExecAsync("update memories set previous_text = text, text = $3, updated_at = now() where id = $1 and user_id = $2 and deleted_at is null", c.Ct, c.In.Id, c.UserId, MemoryRules.Clean(c.In.Text)) == 1 ? new None() : Error.NotFound();
}

/// <summary>The Undo of an edit: the text before the last change comes back (only the person's own live line that has one).</summary>
[NoTool("it undoes a change of a line of the memory of a person")]
public sealed class RevertMemory : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync("update memories set text = previous_text, previous_text = null, updated_at = now() where id = $1 and user_id = $2 and deleted_at is null and previous_text is not null", c.Ct, c.In, c.UserId) == 1 ? new None() : Error.NotFound();
}

/// <summary>Moves one line into the bin (decision 484): not used any more, back within 30 days with <see cref="RestoreMemory"/>.</summary>
[NoTool("it deletes a line of the memory of a person")]
public sealed class DeleteMemory(TimeProvider clock) : Service<Guid, string>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { Danger = Danger.Dangerous };

    /// <summary>The text of the line that went (for the toast: "Zeile gelöscht: ...").</summary>
    protected override async ValueTask<Result<string>> Run(Call<Guid> c)
    {
        var text = await c.Tx.QueryAsync("select text from memories where id = $1 and user_id = $2 and deleted_at is null", r => r.GetString(0), c.Ct, c.In, c.UserId);
        if (text.Count != 1 || !await Bin.DeleteAsync(c.Tx, MemoryRules.BinTable, c.In, c.UserId, clock.GetUtcNow(), c.Ct)) return Error.NotFound();
        return text[0];
    }
}

/// <summary>The Undo of a delete: only the person's own line, only within 30 days; anything else is 404.</summary>
[NoTool("it restores a line of the memory of a person")]
public sealed class RestoreMemory(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.RestoreAsync(c.Tx, MemoryRules.BinTable, c.In, c.UserId, clock.GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}

/// <summary>"Alles löschen": every live line of the person goes into the bin at one moment. Returns that moment (microseconds since 1970) for the Undo of the toast.</summary>
[NoTool("it deletes the whole memory of a person")]
public sealed class ClearMemory(TimeProvider clock) : Service<None, long>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<long>> Run(Call<None> c)
    {
        var at = MemorySql.Micro(clock.GetUtcNow());
        await c.Tx.ExecAsync("update memories set deleted_at = $2 where user_id = $1 and deleted_at is null", c.Ct, c.UserId, at);
        return MemorySql.ToMicro(at);
    }
}

/// <summary>The Undo of "Alles löschen": the lines of the person that went in at that moment come back (within 30 days).</summary>
[NoTool("it restores the memory of a person that was deleted at once")]
public sealed class RestoreAllMemory(TimeProvider clock) : Service<long, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<long> c)
    {
        var at = MemorySql.FromMicro(c.In);
        var done = await c.Tx.ExecAsync("update memories set deleted_at = null where user_id = $1 and deleted_at = $2 and deleted_at > $3", c.Ct, c.UserId, at, clock.GetUtcNow() - Bin.Keep);
        return done > 0 ? new None() : Error.NotFound();
    }
}

/// <summary>The switch "Gedächtnis benutzen": off means the AI reads nothing of it (and the chat offers no way to add lines); nothing is deleted.</summary>
[NoTool("it switches the memory of a person on or off")]
public sealed class SetMemoryUse : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<bool> c)
    {
        await c.Tx.ExecAsync("insert into memory_prefs (user_id, use_in_chats) values ($1, $2) on conflict (user_id) do update set use_in_chats = excluded.use_in_chats", c.Ct, c.UserId, c.In);
        return new None();
    }
}

/// <summary>The lines of the person as a text file (the download). The person's own live lines only.</summary>
[NoTool("it exports the memory of a person")]
public sealed class ExportMemory(TextCatalog texts) : Service<None, string>
{
    public override ServiceInfo Info => new(Op.Read, "ai.chat");

    protected override async ValueTask<Result<string>> Run(Call<None> c)
    {
        var lines = await c.Sql.QueryAsync($"select {MemorySql.Columns} from memories m left join chat_conversations c on c.id = m.source and c.user_id = m.user_id where m.user_id = $1 and m.deleted_at is null order by m.created_at, m.id limit 2000",
            r => MemorySql.Read(r), c.Ct, c.UserId);
        var set = texts.For(c.Caller.Language);          // the headings are in the person's language (a person on "system" gets the family's default)
        return MemoryRules.AsText(lines, kind => Encoding.UTF8.GetString(set.Get("memory.kind." + kind)));
    }
}

/// <summary>
/// "Merken": the person pressed the card of the chat. The line is saved from the stored proposal (the kind and the text the model sent, kept in the tool step), never from anything the browser posts: the press only names the step. Only the
/// person's own chat and a step that still waits; a second press is a 404. Returns the id of the new line.
/// </summary>
[NoTool("it saves a proposal of the chat in the memory of a person")]
public sealed class SaveMemoryProposal : Service<MemoryProposalRef, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<Guid>> Run(Call<MemoryProposalRef> c)
    {
        var rows = await c.Tx.QueryAsync("select m.tool_input from chat_messages m join chat_conversations v on v.id = m.conversation_id where m.id = $2 and v.id = $1 and v.user_id = $3 and v.deleted_at is null and m.role = 'tool' and m.tool_name = $4 and m.tool_state = $5 for update of m",
            r => r.IsDBNull(0) ? "" : r.GetString(0), c.Ct, c.In.Chat, c.In.Message, c.UserId, MemoryRules.ToolName, MemoryRules.Proposed);
        if (rows.Count != 1 || MemoryProposals.Parse(rows[0]) is not { } p) return Error.NotFound();
        var id = Ids.New();
        await c.Tx.ExecAsync("insert into memories (id, user_id, kind, text, source, from_chat, source_message) values ($1, $2, $3, $4, $5, true, $6)", c.Ct, id, c.UserId, p.Kind, p.Text, c.In.Chat, c.In.Message);
        await c.Tx.ExecAsync("update chat_messages set tool_state = $2 where id = $1", c.Ct, c.In.Message, MemoryRules.Saved);
        return id;
    }
}

/// <summary>"Nein": the card is answered and nothing is kept. Only the person's own chat and a step that still waits.</summary>
[NoTool("it declines a proposal of the chat for the memory of a person")]
public sealed class DeclineMemoryProposal : Service<MemoryProposalRef, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<MemoryProposalRef> c) =>
        await c.Tx.ExecAsync("update chat_messages m set tool_state = $4 from chat_conversations v where m.id = $2 and v.id = m.conversation_id and v.id = $1 and v.user_id = $3 and v.deleted_at is null and m.role = 'tool' and m.tool_name = $5 and m.tool_state = $6",
            c.Ct, c.In.Chat, c.In.Message, c.UserId, MemoryRules.Declined, MemoryRules.ToolName, MemoryRules.Proposed) == 1 ? new None() : Error.NotFound();
}

/// <summary>The Undo of "Merken": the line that came from that card goes into the bin and the card waits again. Only the person's own chat and line.</summary>
[NoTool("it takes back a saved proposal of the chat")]
public sealed class UndoMemoryProposal(TimeProvider clock) : Service<MemoryProposalRef, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override async ValueTask<Result<None>> Run(Call<MemoryProposalRef> c)
    {
        var step = await c.Tx.ExecAsync("update chat_messages m set tool_state = $4 from chat_conversations v where m.id = $2 and v.id = m.conversation_id and v.id = $1 and v.user_id = $3 and v.deleted_at is null and m.role = 'tool' and m.tool_name = $5 and m.tool_state = $6",
            c.Ct, c.In.Chat, c.In.Message, c.UserId, MemoryRules.Proposed, MemoryRules.ToolName, MemoryRules.Saved);
        if (step != 1) return Error.NotFound();
        await c.Tx.ExecAsync("update memories set deleted_at = $3 where source_message = $1 and user_id = $2 and deleted_at is null", c.Ct, c.In.Message, c.UserId, clock.GetUtcNow());
        return new None();
    }
}

/// <summary>What a proposal of the model looks like when it is kept in the tool step: the arguments of the call, checked. Pure.</summary>
public static class MemoryProposals
{
    public sealed record Proposal(string Kind, string Text);

    /// <summary>The proposal in the arguments (<c>{"kind":"goal","text":"..."}</c>), or null when they are not a valid one. The text is cleaned; more than 300 characters is not valid (it is never cut: the person should see what is saved).</summary>
    public static Proposal? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var root = doc.RootElement;
            if (!root.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String || !root.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) return null;
            var kind = (k.GetString() ?? "").Trim().ToLowerInvariant();
            var text = MemoryRules.Clean(t.GetString());
            return MemoryRules.KindOk(kind) && MemoryRules.TextOk(text) ? new Proposal(kind, text) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The arguments as they are kept in the tool step.</summary>
    public static string Json(Proposal p) => JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = p.Kind, ["text"] = p.Text });
}
