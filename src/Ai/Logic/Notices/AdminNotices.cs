using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Ui;
using Base.Web.Notifications;

namespace Ai;

/// <summary>What <see cref="AdminNotices.SendOnceAsync"/> did: sent now (at least one admin got it), claimed before (nothing sent), failed (nobody got it, the claim was given back) or no admin to tell (nothing claimed).</summary>
public enum NoticeResult { Sent, Already, Failed, NoAdmins }

/// <summary>
/// A notice to the admins of the instance, told ONCE per key (decisions D-1, D-5, D-6 of 15 Dec). The one door for it: the key is claimed in the table <c>admin_notices</c> first (one conditional insert), so a restart, a second worker or two
/// calls at the same moment never send it twice; the notice goes through base's <see cref="Notifier"/> to every active administrator (the people with the role admin who can sign in), in the language each of them chose. A state that
/// is told again after it ended (Codex not ready, then ready, then not ready again) is released with <see cref="ReleaseAsync"/> when the state ends. Texts carry values only through the placeholders of the text file, never a key or a content.
/// </summary>
public sealed class AdminNotices(DataSources data, Notifier notifier, TextCatalog texts, TimeProvider time, ILogger<AdminNotices> log)
{
    private const int KeepDays = 120;
    private DateOnly _pruned;

    /// <summary>The same condition as the base's count of active administrators (people who can sign in), with the language of each.</summary>
    private const string AdminsSql = "select u.id, coalesce((select value #>> '{}' from person_settings where user_id = u.id and key = 'lang'), 'de') from users u " +
        "where u.state = 'active' and u.hub_ended_at is null and 'admin' = any(u.roles) and (u.totp_confirmed or u.hub_sub is not null)";

    /// <summary>The ids of the active admins and their languages.</summary>
    public async Task<IReadOnlyList<(Guid Id, string Language)>> AdminsAsync(CancellationToken ct) =>
        await data.Read.QueryAsync(AdminsSql, r => (r.GetGuid(0), r.GetString(1)), ct);

    /// <summary>Whether this key was claimed (and not released).</summary>
    public async Task<bool> HeldAsync(string key, CancellationToken ct) =>
        await data.Read.ScalarAsync<long>("select count(*) from admin_notices where key = $1", ct, key) > 0;

    /// <summary>
    /// Claims the key and, only when it was free, sends the notice to every admin. <paramref name="textKey"/> names <c>{textKey}.title</c> and <c>{textKey}.body</c> in the texts; <paramref name="values"/> fill their <c>{name}</c> placeholders.
    /// When sending fails the claim is given back, so the next try may send it.
    /// </summary>
    public async Task<NoticeResult> SendOnceAsync(string key, string kind, string textKey, string link, string level, IReadOnlyDictionary<string, string>? values, CancellationToken ct)
    {
        var admins = await AdminsAsync(ct);
        if (admins.Count == 0) return NoticeResult.NoAdmins;          // nobody to tell: nothing is claimed, the next look tries again
        if (await data.Write.ExecAsync("insert into admin_notices (key, sent_at) values ($1, $2) on conflict (key) do nothing", ct, key, time.GetUtcNow()) != 1) return NoticeResult.Already;
        var sent = 0;
        try
        {
            foreach (var (id, language) in admins)
            {
                try
                {
                    var set = texts.For(language);
                    var title = Fill(Encoding.UTF8.GetString(set.Get(textKey + ".title")), values);
                    var body = Fill(Encoding.UTF8.GetString(set.Get(textKey + ".body")), values);
                    await notifier.SendAsync(id, new NotificationDraft(kind, title, body, link, level, key.Length <= NotificationRules.MaxKey ? key : null), ct);
                    sent++;
                }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Admin notice {Kind} could not be sent to one admin ({Type}).", kind, e.GetType().Name); }          // the others still get it
            }
        }
        catch (OperationCanceledException)
        {
            if (sent == 0) await data.Write.ExecAsync("delete from admin_notices where key = $1", CancellationToken.None, key);          // a shutdown in the middle must not burn the key
            throw;
        }
        if (sent == 0)
        {
            await data.Write.ExecAsync("delete from admin_notices where key = $1", CancellationToken.None, key);          // nobody got it: the next try may send it
            return NoticeResult.Failed;
        }
        await PruneAsync(ct);
        return NoticeResult.Sent;          // once any admin got it the notice counts as sent: a try again would tell that admin twice
    }

    /// <summary>Gives a key back: the state it told about is over, so the next time it begins it is told again.</summary>
    public Task ReleaseAsync(string key, CancellationToken ct) => data.Write.ExecAsync("delete from admin_notices where key = $1", ct, key);

    /// <summary>Fills <c>{name}</c> in a text. Pure.</summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string>? values)
    {
        if (values is null) return text;
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text;
    }

    /// <summary>Once a day: the claims older than the keep time go, except the state ones (prefix "state:"), which end only by their own release.</summary>
    private async Task PruneAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        if (_pruned == today) return;
        _pruned = today;
        await data.Write.ExecAsync("delete from admin_notices where sent_at < $1 and key not like 'state:%'", ct, time.GetUtcNow().AddDays(-KeepDays));
    }
}
