using System.Text;
using System.Text.Json.Serialization;

namespace Ai.Integrations;

/// <summary>Stand einer Geraete-Anmeldung: starting, waiting (Adresse und Code stehen), succeeded, failed, cancelled, expired.</summary>
/// <remarks>Address and code are for the page only: the sign-in belongs to the person, so they are never serialised (a tool's answer says the state alone).</remarks>
public sealed record CodexLoginState(string State, [property: JsonIgnore] string? Url, [property: JsonIgnore] string? Code);

/// <summary>
/// Ein laufendes `codex login --device-auth`: JulOS zeigt Adresse und Code, die Person meldet sich im eigenen Browser an, JulOS sieht nur, wie der Prozess endet. Kein Passwort
/// geht durch JulOS. Die Ausgabe wird von Farbcodes befreit und nur Adresse und Code werden daraus genommen.
/// </summary>
internal sealed class CodexDeviceLogin : IDisposable
{
    /// <summary>Der Code des Programms gilt 15 Minuten; die Anmeldung wird eine Minute laenger abgewartet (16), damit das Programm selbst zuerst "abgelaufen" meldet.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(16);

    private readonly ICodexProcess _process;
    private readonly CancellationTokenSource _lifetime;
    private readonly TimeProvider _time;
    private volatile string _state = "starting";
    private volatile string? _url, _code;
    private int _cancelled;

    private CodexDeviceLogin(ICodexProcess process, TimeProvider time, TimeSpan lifetime)
    {
        _process = process; _time = time;
        _lifetime = new CancellationTokenSource(lifetime);
    }

    /// <summary>Endet mit true, wenn die Person sich angemeldet hat.</summary>
    public Task<bool> Completed { get; private set; } = Task.FromResult(false);

    public CodexLoginState Snapshot() => new(_state, _state == "waiting" ? _url : null, _state == "waiting" ? _code : null);

    public static CodexDeviceLogin Start(ICodexProcess process, TimeProvider time, TimeSpan? lifetime = null)
    {
        var login = new CodexDeviceLogin(process, time, lifetime ?? Lifetime);
        process.StandardInput.Close();
        var reading = login.ReadAsync(new StreamReader(process.StandardOutput, Encoding.UTF8));
        login.Completed = login.WatchAsync(reading);
        return login;
    }

    public void Cancel() { Interlocked.Exchange(ref _cancelled, 1); Stop(); }

    private void Stop()
    {
        _process.Kill();
    }

    private async Task ReadAsync(StreamReader reader)
    {
        var lines = new LineReader(reader, 64 * 1024);
        try
        {
            while (await lines.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (_url is null) { if (CodexProtocol.LoginAddress(line) is { } u) _url = u.AbsoluteUri; }
                else if (_code is null && CodexProtocol.LoginCode(line) is { } code) { _code = code; _state = "waiting"; }
            }
        }
        catch (AiProviderException) { Stop(); }       // eine absurd lange Zeile: das Programm wird beendet, die Anmeldung gilt als fehlgeschlagen
    }

    private async Task<bool> WatchAsync(Task reading)
    {
        try
        {
            var exit = await _process.WaitForExitAsync(_lifetime.Token);
            await reading;
            var ok = exit == 0 && Volatile.Read(ref _cancelled) == 0;
            _state = ok ? "succeeded" : Volatile.Read(ref _cancelled) == 1 ? "cancelled" : "failed";
            return ok;
        }
        catch (OperationCanceledException) { Stop(); _state = Volatile.Read(ref _cancelled) == 1 ? "cancelled" : "expired"; return false; }
        catch (InvalidOperationException) { _state = "failed"; return false; }
    }

    public void Dispose() { Stop(); _lifetime.Dispose(); _process.Dispose(); }
}
