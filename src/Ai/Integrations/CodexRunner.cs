using System.Threading.Channels;

namespace Ai.Integrations;

/// <summary>Was die Bruecke vom Codex-Programm will. Immer eine feste Auswahl, nie ein freier Text: ueber den Socket zum eigenen Container geht nur der Name des Befehls.</summary>
public enum CodexCommand { AppServer, Login, LoginStatus, Logout, Version, SelfTest }

/// <summary>Die Angaben des Selbsttests: der Pfad der Kanarien-Datei, wie JulOS ihn sieht, und das Wort darin.</summary>
public sealed record CodexSelfTestArgs(string CanaryPath, string Word);

/// <summary>Ein laufender Aufruf des Programms. Ein- und Ausgabe sind Byte-Stroeme (UTF-8, Zeilen); bei Login, LoginStatus und Logout ist die Fehlerausgabe in die Ausgabe gemischt.</summary>
public interface ICodexProcess : IDisposable
{
    Stream StandardInput { get; }
    Stream StandardOutput { get; }
    Task<int> WaitForExitAsync(CancellationToken ct);
    void Kill();
}

/// <summary>Wie das Programm gestartet wird: ueber den Socket im eigenen Container (SocketRunner; die Variante im selben Container gibt es in dieser App nicht, siehe docs/DECISIONS.md).</summary>
public interface ICodexRunner
{
    /// <summary>true, wenn das Programm in einem eigenen Container laeuft (Socket): die Selbstpruefung gibt die Bruecke frei. In dieser App immer true.</summary>
    bool Isolated { get; }
    /// <summary>Installiert (lokal) oder erreichbar (Socket), Stand des letzten <see cref="RefreshAsync"/>.</summary>
    bool Available { get; }
    string? Version { get; }
    /// <summary>Der Arbeitsordner des Programms, so wie das Programm ihn sieht.</summary>
    string WorkDirectory { get; }
    /// <summary>Fragt nach (Socket: Version), hoechstens alle paar Sekunden wirklich; lokal nichts.</summary>
    Task RefreshAsync(CancellationToken ct);
    /// <summary>Startet den Befehl. Wirft <see cref="AiProviderException"/> (not_installed, provider_unavailable), wenn das nicht geht.</summary>
    ICodexProcess Start(CodexCommand command, CodexSelfTestArgs? selfTest = null);
}

/// <summary>Ein Lese-Strom ueber eine Warteschlange von Stuecken (zwei Quellen, eine Ausgabe).</summary>
internal sealed class ChannelReadStream(ChannelReader<byte[]> reader) : Stream
{
    private byte[] _current = [];
    private int _pos;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (_pos >= _current.Length)
        {
            if (!await reader.WaitToReadAsync(ct)) return 0;
            if (reader.TryRead(out var next)) { _current = next; _pos = 0; }
        }
        var n = Math.Min(buffer.Length, _current.Length - _pos);
        _current.AsMemory(_pos, n).CopyTo(buffer);
        _pos += n;
        return n;
    }
}
