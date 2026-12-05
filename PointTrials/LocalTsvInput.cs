#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>Explicit local file input. No network, persistence, or operation sender.</summary>
public sealed class LocalTsvInput
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public PastedTrialTable? Table { get; private set; }
    public string? FileName { get; private set; }
    public void Clear() { Table = null; FileName = null; }
    public async Task LoadAsync(string? path, CancellationToken token)
    {
        Clear(); // A cancelled selection or failed replacement never leaves the previous definition armed.
        if (path == null) return;
        var text = await ReadTextAsync(path, token);
        token.ThrowIfCancellationRequested();
        var parsed = PastedTrialTable.Parse(text);
        token.ThrowIfCancellationRequested();
        Table = parsed; FileName = Path.GetFileName(path);
    }
    internal static async Task<string> ReadTextAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > MaxBytes) throw new InvalidDataException("TSVファイルは5MB以下にしてください");
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await file.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > MaxBytes) throw new InvalidDataException("TSVファイルは5MB以下にしてください");
            memory.Write(buffer, 0, read);
        }
        var bytes = memory.ToArray();
        string text;
        try { text = Decode(bytes); }
        catch (DecoderFallbackException e) { throw new InvalidDataException("文字コードが不正です。UTF-8、またはBOM付きUTF-16のTSVで保存してください", e); }
        return text;
    }
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 4 && ((bytes[0] == 0xff && bytes[1] == 0xfe && bytes[2] == 0 && bytes[3] == 0)
            || (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xfe && bytes[3] == 0xff)))
            throw new InvalidDataException("UTF-32は未対応です。UTF-8で保存してください");
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
            return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
        return new UTF8Encoding(false, true).GetString(bytes);
    }
}
