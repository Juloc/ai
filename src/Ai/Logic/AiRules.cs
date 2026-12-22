using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Ai;

/// <summary>Wo das Budget einer App steht: Verbrauch und Grenze je Tag und Monat, in Tokens (Grenze null: keine).</summary>
public sealed record AiBudget(long DayUsed, long? DayLimit, long MonthUsed, long? MonthLimit)
{
    /// <summary>"day" oder "month", wenn eine Grenze erreicht ist, sonst null. (Je Person heissen die Bereiche person_day und person_month, siehe <see cref="AiRules.PersonScope"/>.)</summary>
    public string? Exceeded => DayLimit is { } d && DayUsed >= d ? "day" : MonthLimit is { } m && MonthUsed >= m ? "month" : null;

    /// <summary>"day" oder "month", wenn der Verbrauch 80 % einer Grenze erreicht hat (und sie noch nicht ueberschritten ist), sonst null.</summary>
    public string? Warning => Exceeded is not null ? null : DayLimit is { } d && DayUsed * 5 >= d * 4 ? "day" : MonthLimit is { } m && MonthUsed * 5 >= m * 4 ? "month" : null;
}

/// <summary>Reine Regeln des KI-Zugangs: App-Schluessel, erlaubte Modelle, Grenzen, Eingaben. Ohne Datenbank, einzeln pruefbar.</summary>
public static class AiRules
{
    public const string KeyPrefix = "jos_ai_";
    public static readonly string[] ProviderIds = ["codex", "openai", "anthropic", "openrouter"];
    /// <summary>Providers that forward requests to third parties: not trusted. A later per-app setting keeps apps with money, documents or health away from them (docs/DECISIONS.md).</summary>
    public static bool IsTrusted(string providerId) => providerId != "openrouter";
    /// <summary>Der Fake-Anbieter ist nur mit AI_FAKE=on da; er ist kein Teil der festen Liste der Datenbank.</summary>
    public const string FakeId = "fake";
    public static readonly string[] Efforts = ["minimal", "low", "medium", "high", "xhigh"];

    /// <summary>Die Rechte eines Schluessels: ai (die KI-API), notify und bindings (beide noch ohne Weg: sie lassen sich speichern, tun aber nichts).</summary>
    public static readonly string[] Scopes = ["ai", "notify", "bindings"];

    /// <summary>The scopes the form of an app offers: only what works today. "notify" and "bindings" stay valid for what is stored and for the system door, but a person is not offered a right that does nothing.</summary>
    public static readonly string[] OfferedScopes = ["ai"];

    /// <summary>The scope of the key that lets JulOS (the owner's centre) make, change and remove app entries through /api/system/apps. Such a key has this scope ONLY and can reach nothing else.</summary>
    /// <summary>The right of connect that lets the centre manage app entries (not a right of an app entry).</summary>
    public const string ManageScope = "apps.manage";
    public const string PersonHeader = "X-AI-Person";

    public const int MaxNameLength = 60;
    public const int MaxRatePerMinute = 600;
    public const int DefaultMaxTokens = 1024;
    public const int MaxMaxTokens = 16384;
    public const int MaxMessages = 100;
    public const int MaxTextBytes = 256 * 1024;
    public const int MaxBodyTextOnly = 320 * 1024;
    public const int MaxBodyWithFiles = 12 * 1024 * 1024;
    public const int MaxResponseChars = 2_000_000;
    public const int MaxConcurrentPerApp = 2;
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(5);

    /// <summary>Ein neuer Schluessel: Vorsatz und 256 Zufallsbit (URL-sicher kodiert). Er wird nur einmal angezeigt.</summary>
    public static string NewKey() => KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>SHA-256 des Schluessels: nur das wird gespeichert. Der Schluessel hat 256 Bit Zufall, ein schneller Hash genuegt (nichts zu erraten).</summary>
    public static byte[] HashKey(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    public static string KeyHint(string key) => key.Length <= 4 ? "" : key[^4..];

    /// <summary>Der Schluessel aus "Authorization: Bearer ...", sonst null.</summary>
    public static string? BearerKey(string? header)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var key = header[7..].Trim();
        return key.Length is > 0 and <= 200 ? key : null;
    }

    /// <summary>Der Schluessel einer App unter allen gespeicherten Hashes: jeder wird verglichen, ohne frueher aufzuhoeren, damit die Dauer nichts verraet.</summary>
    public static T? Match<T>(byte[] hash, IEnumerable<(byte[] Hash, T Item)> candidates) where T : class
    {
        T? found = null;
        foreach (var (h, item) in candidates)
            if (CryptographicOperations.FixedTimeEquals(hash, h)) found = item;
        return found;
    }

    /// <summary>Ob eine Modell-Kennung "anbieter/modell" zu einem erlaubten Eintrag passt ("anbieter" erlaubt alle seine Modelle).</summary>
    public static bool Allows(IEnumerable<string> allowed, string modelId)
    {
        var slash = modelId.IndexOf('/');
        if (slash <= 0 || slash == modelId.Length - 1) return false;
        var provider = modelId[..slash];
        return allowed.Any(a => string.Equals(a, provider, StringComparison.Ordinal) || string.Equals(a, modelId, StringComparison.Ordinal));
    }

    public static bool TrySplitModel(string? id, out string provider, out string model)
    {
        provider = model = "";
        if (id is null || id.Length > 200) return false;
        var slash = id.IndexOf('/');
        if (slash <= 0 || slash == id.Length - 1) return false;
        provider = id[..slash]; model = id[(slash + 1)..];
        return model.All(c => !char.IsControl(c) && c != ' ');
    }

    /// <summary>Prueft die Liste der erlaubten Anbieter oder Modelle; gibt die bereinigte Liste oder einen Fehlertext zurueck.</summary>
    public static (string[]? Allowed, string? Error) ValidateAllowed(string[]? input, bool fakeEnabled)
    {
        if (input is null || input.Length == 0) return (null, "Mindestens einen Anbieter erlauben.");
        var list = new List<string>();
        foreach (var raw in input)
        {
            if (raw is null) return (null, "Unbekannter Anbieter oder Modell: ");
            var a = raw.Trim();
            var provider = a.Contains('/') ? a[..a.IndexOf('/')] : a;
            var known = ProviderIds.Contains(provider) || fakeEnabled && provider == FakeId;
            if (!known || a.Length > 200 || a.Contains('/') && !TrySplitModel(a, out _, out _)) return (null, "Unbekannter Anbieter oder Modell: " + AiTextShort(a));
            if (!list.Contains(a)) list.Add(a);
        }
        return list.Count > 40 ? (null, "Zu viele Einträge.") : ([.. list], null);
    }

    /// <summary>
    /// The first entry of the text of the allowed models that is wrong, with its line (counted from 1, as the person sees the lines of the field): an unknown provider, a bad model, or (for a sensitive app) a provider that is not trusted.
    /// Null when every entry is fine or the text is empty. "fake" counts as known here: whether the test provider is on is not this rule's to know, the service still refuses it.
    /// </summary>
    public static (int Line, string Entry)? FirstBadAllowedLine(string? text, bool sensitive = false)
    {
        var lines = (text ?? "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            foreach (var raw in lines[i].Split([',', ' ', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var provider = raw.Contains('/') ? raw[..raw.IndexOf('/')] : raw;
                var known = ProviderIds.Contains(provider) || provider == FakeId;
                if (!known || raw.Length > 200 || raw.Contains('/') && !TrySplitModel(raw, out _, out _) || sensitive && !IsTrusted(provider)) return (i + 1, AiTextShort(raw));
            }
        return null;
    }

    private static string AiTextShort(string s) => s.Length <= 40 ? s : s[..40] + "…";

    public static string? ValidateName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Ein Name fehlt." : name.Trim().Length > MaxNameLength ? $"Der Name darf höchstens {MaxNameLength} Zeichen haben." : name.Any(char.IsControl) ? "Der Name enthält Steuerzeichen." : null;

    /// <summary>Prueft die Rechte einer App: nur bekannte, mindestens eines, ohne Doppelte, in fester Reihenfolge.</summary>
    public static (string[]? Scopes, string? Error) ValidateScopes(string[]? input)
    {
        if (input is null || input.Length == 0) return (null, "Mindestens ein Recht (ai, notify, bindings) wählen.");
        if (input.Any(s => s is null || !Scopes.Contains(s))) return (null, "Unbekanntes Recht; erlaubt sind ai, notify und bindings.");
        return ([.. Scopes.Where(input.Contains)], null);
    }

    /// <summary>Die Kennung der Person aus X-AI-Person: 22 bis 64 Zeichen aus A-Z a-z 0-9 _ - (eine zufaellige Kennung der App, nie ein Name oder eine Adresse).</summary>
    public static bool ValidPerson(string? label) =>
        label is { Length: >= 22 and <= 64 } && label.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    /// <summary>Die Bereiche der Grenzen je Person ("day" wird "person_day", "month" wird "person_month").</summary>
    public static string? PersonScope(string? scope) => scope is null ? null : "person_" + scope;

    /// <summary>Die Grenze je Person aus den Einstellungen: 0 oder leer heisst keine Grenze; sonst nur eine ganze Zahl bis 10^12.</summary>
    public static (long? Limit, string? Error) ValidatePersonLimit(long? value) =>
        value is null or 0 ? (null, null) : value is < 0 or > 1_000_000_000_000 ? (null, "Die Grenze je Person ist 0 (keine) oder eine Zahl von Tokens.") : (value, null);

    public static bool ValidEffort(string? effort) => effort is null || Efforts.Contains(effort);

    /// <summary>Schaetzung fuer ein Bild in Tokens (pauschal); der Anbieter nennt sie erst, wenn er antwortet.</summary>
    public const int TokensPerImage = 1000;

    /// <summary>Estimate for a PDF page in tokens (flat); the provider reports the real number only when it answers. The larger of the report and the estimate is booked.</summary>
    public const int TokensPerPdfPage = 1500;
    public const int MaxDocuments = 5;

    /// <summary>
    /// The estimate of a PDF in tokens, decoded once: the larger of the page objects counted (1500 each) and the bytes divided by 3000 (a compressed PDF hides its page objects). At least one page.
    /// </summary>
    public static int PdfTokens(string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            return (int)Math.Min(int.MaxValue, Math.Max((long)CountPages(bytes) * TokensPerPdfPage, bytes.Length / 3000));
        }
        catch (FormatException) { return (int)Math.Min(int.MaxValue, Math.Max(TokensPerPdfPage, base64.Length / 4000L)); }
    }

    private static int CountPages(byte[] bytes)
    {
        try
        {
            var text = System.Text.Encoding.Latin1.GetString(bytes);
            return Math.Max(1, System.Text.RegularExpressions.Regex.Count(text, @"/Type\s*/Page(?![A-Za-z])", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(2)));
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return Math.Max(1, bytes.Length / 70_000); }
    }

    /// <summary>Whether a fallback model may be set: it must be one the app may use, and an app that is sensitive (money, documents, health) never falls back to a provider that is not trusted.</summary>
    public static string? ValidateFallback(string? model, string[] allowed, bool sensitive)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        if (!TrySplitModel(model.Trim(), out var provider, out _)) return "Das Ausweichmodell ist anbieter/modell.";
        if (!Allows(allowed, model.Trim())) return "Das Ausweichmodell muss eines der erlaubten Modelle sein.";
        if (sensitive && !IsTrusted(provider)) return "Eine App mit Geld, Dokumenten oder Gesundheit darf nicht auf einen nicht vertrauenswürdigen Anbieter ausweichen.";
        return null;
    }

    /// <summary>
    /// Was gebucht wird: das Groessere aus der Angabe des Anbieters und der eigenen Schaetzung, je fuer Eingabe und Ausgabe. Fehlt die Angabe, ist sie 0 oder heisst bei einer anderen
    /// Version anders, greift die Schaetzung; sie ist die Untergrenze, nicht nur der Notbehelf. Bricht der Aufrufer ab und der Anbieter nannte keine Ausgabe (Denkmodelle rechnen auch
    /// ohne sichtbaren Text), gilt mindestens maxTokens als Ausgabe: ein Abbruch kommt nicht billiger als ein Ende.
    /// </summary>
    public static (long In, long Out) Book(long reportedIn, long reportedOut, long estimatedIn, long estimatedOut, bool aborted, int maxTokens)
    {
        var tin = Math.Max(Math.Max(0, reportedIn), estimatedIn);
        var tout = Math.Max(Math.Max(0, reportedOut), estimatedOut);
        if (aborted && reportedOut <= 0) tout = Math.Max(tout, maxTokens);
        return (tin, tout);
    }
}

/// <summary>
/// Bremse fuer falsche Schluessel: zaehlt Fehlversuche je Adresse in einem Zeitfenster; ab <see cref="Max"/> wird die Adresse gesperrt, bis das Fenster um ist, und zwar BEVOR ein Schluessel
/// geprueft wird (sonst koennte ein richtiger Treffer trotz Sperre durchgehen und die Grenze waere keine). Auch eine Anfrage ganz ohne Schluessel zaehlt.
/// </summary>
public sealed class AiAuthLimiter(TimeProvider time, int max = 20, TimeSpan? window = null)
{
    public int Max { get; } = max;
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> _fails = new();

    public bool Blocked(string client)
    {
        if (!_fails.TryGetValue(client, out var f)) return false;
        if (time.GetUtcNow() - f.Start >= _window) { _fails.TryRemove(client, out _); return false; }
        return f.Count >= Max;
    }

    /// <summary>Wie viele Adressen die Tabelle hoechstens merkt; mehr gleichzeitig falsche Adressen werden nicht mehr einzeln gezaehlt (der Speicher waechst nicht ohne Grenze).</summary>
    public const int MaxTracked = 10_000;
    private DateTimeOffset _lastSweep;

    public int Tracked => _fails.Count;

    public void Fail(string client)
    {
        var now = time.GetUtcNow();
        if (!_fails.ContainsKey(client) && _fails.Count >= MaxTracked)
        {
            // Voll: hoechstens einmal je Fenster aufraeumen (nicht bei jedem Fehlversuch die ganze Tabelle ablaufen), sonst die neue Adresse nicht merken
            if (now - _lastSweep < _window) return;
            _lastSweep = now;
            foreach (var (k, v) in _fails) if (now - v.Start >= _window) _fails.TryRemove(k, out _);
            if (_fails.Count >= MaxTracked) return;
        }
        _fails.AddOrUpdate(client, _ => (now, 1), (_, old) => now - old.Start >= _window ? (now, 1) : (old.Start, old.Count + 1));
    }
}

/// <summary>Gleichzeitige Anfragen je App begrenzen.</summary>
public sealed class AiConcurrency(int perApp)
{
    private readonly ConcurrentDictionary<Guid, int> _active = new();

    public bool TryEnter(Guid app)
    {
        var ok = false;
        _active.AddOrUpdate(app, _ => { ok = true; return 1; }, (_, n) => { ok = n < perApp; return ok ? n + 1 : n; });
        return ok;
    }

    public void Leave(Guid app) => _active.AddOrUpdate(app, 0, (_, n) => Math.Max(0, n - 1));
}

/// <summary>The reservations of running calls that are counted in units of their own: an instance for each unit, so tokens, characters and pieces are never added up.</summary>
public abstract class UnitReservations
{
    private readonly BudgetReservations _held = new();
    public SemaphoreSlim Gate => _held.Gate;
    public long ReservedForApp(Guid app) => _held.ReservedForApp(app);
    public void Reserve(Guid app, string? person, long units) => _held.Reserve(app, person, units);
    public void Release(Guid app, string? person, long units) => _held.Release(app, person, units);
}

/// <summary>Speech: characters.</summary>
public sealed class SpeechReservations : UnitReservations;

/// <summary>Pictures: pieces.</summary>
public sealed class PictureReservations : UnitReservations;

/// <summary>
/// Reserved tokens of the calls that are running now, per app and per person label (across apps). A budget is checked against what is booked, but a running call is booked only when it ends, so parallel calls
/// would all pass a budget at 99 %; each call reserves its estimate (input plus maxTokens) before the provider is called, and the next check counts the reservations of the OTHER running calls too.
/// In process only (one container per app, OPS-01; a reservation lives at most <see cref="AiRules.MaxDuration"/>), no table. The check and the reservation are one step under <see cref="Gate"/>.
/// </summary>
public sealed class BudgetReservations
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, long> _apps = new();
    private readonly Dictionary<string, long> _persons = new(StringComparer.Ordinal);

    /// <summary>Held from the budget check until the reservation is made, so two calls cannot both pass on the same snapshot.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public long ReservedForApp(Guid app) { lock (_lock) return _apps.GetValueOrDefault(app); }
    public long ReservedForPerson(string person) { lock (_lock) return _persons.GetValueOrDefault(person); }

    public void Reserve(Guid app, string? person, long tokens)
    {
        lock (_lock)
        {
            _apps[app] = _apps.GetValueOrDefault(app) + tokens;
            if (person is not null) _persons[person] = _persons.GetValueOrDefault(person) + tokens;
        }
    }

    public void Release(Guid app, string? person, long tokens)
    {
        lock (_lock)
        {
            Take(_apps, app, tokens);
            if (person is not null) Take(_persons, person, tokens);
        }
    }

    private static void Take<TKey>(Dictionary<TKey, long> map, TKey key, long tokens) where TKey : notnull
    {
        var left = map.GetValueOrDefault(key) - tokens;
        if (left > 0) map[key] = left; else map.Remove(key);
    }

    /// <summary>The booked budget plus what the other running calls hold (the same for day and month: a reservation is short-lived).</summary>
    public static AiBudget With(AiBudget booked, long reserved) => booked with { DayUsed = booked.DayUsed + reserved, MonthUsed = booked.MonthUsed + reserved };
}
