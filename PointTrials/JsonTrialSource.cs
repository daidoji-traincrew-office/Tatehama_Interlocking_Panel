#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>利用者が指定したローカルの試験定義を読み取る。外部サービスへ送信・保存しない。</summary>
public sealed class JsonTrialSource : IPointTrialSource
{
    public IReadOnlyList<TrialRow> Rows { get; }
    private JsonTrialSource(TrialRow[] rows) => Rows = rows;
    public static JsonTrialSource Parse(string json)
    {
        var rows = JsonSerializer.Deserialize<TrialRow[]>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("試験定義は行の配列で指定してください");
        if (rows.Length == 0 || rows.Any(r => r == null || r.SourceRow < 1 || string.IsNullOrWhiteSpace(r.Station)
            || r.Number == null || r.ControlledPoints == null || r.ControlledPoints.Any(string.IsNullOrWhiteSpace)
            || r.Routes == null || r.Routes.Count is < 1 or > 3 || r.Routes.Any(t => t == null || string.IsNullOrWhiteSpace(t.Name)
                || string.IsNullOrWhiteSpace(t.Lever) || string.IsNullOrWhiteSpace(t.OriginLayer)
                || t.Evidence == null || t.Evidence.Any(e => e == null || e.Field == null || e.Before == null || e.After == null)
                || t.Lights == null || t.Tracks == null || t.Lights.Concat(t.Tracks).Any(v => v == null || string.IsNullOrWhiteSpace(v.Layer) || string.IsNullOrWhiteSpace(v.Part)))))
            throw new InvalidDataException("試験定義の行・進路・設備対応を確認してください");
        return new(rows);
    }
    public static async Task<JsonTrialSource> LoadAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 5 * 1024 * 1024) throw new InvalidDataException("試験定義は5MB以下にしてください");
        return Parse(await File.ReadAllTextAsync(path, token));
    }
    public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(Rows); }
}
