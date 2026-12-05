#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualBasic.FileIO;

namespace Tatehama_Interlocking_Panel.PointTrials;

// Read-only local reference. No bundled station data, network, or inferred Z-suffix aliases.
public sealed record TrialMasterRoute(string Name, IReadOnlyDictionary<string, int> Points,
    IReadOnlyList<string> Tracks, IReadOnlyList<string> Signals, string Evidence, string? Error)
{
    // Formal RendoTable 名称 (including inherited 同上), never inferred from the route name.
    public string Kind { get; init; } = "";
    public bool IsGuidance => Kind == "誘導信号機";
    public IReadOnlyList<string> SharedSignals { get; init; } = Array.Empty<string>();
}
public sealed record TrialCentralPair(string Source, string Target);
public sealed record TrialMaster(IReadOnlyList<TrialMasterRoute> Routes)
{
    public IReadOnlyList<TrialCentralPair> CentralPairs { get; init; } = Array.Empty<TrialCentralPair>();
    public static async Task<TrialMaster> LoadAsync(string directory, CancellationToken token)
    {
        int totalCharacters = 0;
        async Task<string> Read(string path)
        {
            var text = await LocalTsvInput.ReadTextAsync(path, token);
            totalCharacters += text.Length;
            if (totalCharacters > 16 * 1024 * 1024) throw new InvalidDataException("マスターCSVの合計サイズが大きすぎます");
            return text;
        }
        var routes = await Read(Path.Combine(directory, "進路.csv"));
        var signals = await Read(Path.Combine(directory, "信号リスト.csv"));
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = Directory.GetFiles(Path.Combine(directory, "RendoTable"), "*.csv");
        if (files.Length > 100) throw new InvalidDataException("連動図表CSVが多すぎます");
        foreach (var file in files.OrderBy(p => p, StringComparer.Ordinal))
        {
            string station = Path.GetFileNameWithoutExtension(file);
            if (!Regex.IsMatch(station, @"\A[A-Za-z][A-Za-z0-9]*\z")) continue;
            tables.Add(station, await Read(file));
        }
        string pairPath = Path.Combine(directory, "総括制御ペア一覧.csv");
        string? pairs = File.Exists(pairPath) ? await Read(pairPath) : null;
        return await Task.Run(() => Parse(routes, signals, tables, pairs), token);
    }

    public static TrialMaster Parse(string routeCsv, string signalCsv, IReadOnlyDictionary<string, string> tables, string? pairCsv = null)
    {
        var locks = Csv(routeCsv); var signals = Csv(signalCsv);
        if (locks.Count == 0 || locks[0].ElementAtOrDefault(0) != "進路名") throw new InvalidDataException("進路.csvの見出しが一致しません");
        if (signals.Count == 0 || signals[0].ElementAtOrDefault(0) != "DB名") throw new InvalidDataException("信号リスト.csvの見出しが一致しません");
        var routeColumns = Enumerable.Range(1, 11).Select(n => Array.IndexOf(signals[0], "対応進路名" + n)).ToArray();
        if (routeColumns.Any(n => n < 0) || Enumerable.Range(1, 11).Any(n => signals[0].Count(h => h == "対応進路名" + n) != 1)) throw new InvalidDataException("信号の対応進路名1～11が必要です");
        var lockRows = locks.Skip(1).GroupBy(r => r[0], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var signalBindings = signals.Skip(1).GroupBy(r => r[0], StringComparer.Ordinal).Where(g => g.Count() == 1)
            .Select(g => g.Single()).Select(r => (Name: r[0], Routes: routeColumns.Select(c => r.ElementAtOrDefault(c))
                .Where(x => !string.IsNullOrWhiteSpace(x) && x != "なし").Distinct(StringComparer.Ordinal).ToArray())).ToArray();
        var exclusiveSignals = signalBindings.Where(s => s.Routes.Length == 1).GroupBy(s => s.Routes[0]!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Name).ToArray(), StringComparer.Ordinal);
        var sharedSignalsByRoute = signalBindings.Where(s => s.Routes.Length > 1).SelectMany(s => s.Routes.Select(r => (Route: r!, s.Name)))
            .GroupBy(s => s.Route, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(s => s.Name).ToArray(), StringComparer.Ordinal);
        var result = new List<TrialMasterRoute>();
        var pairs = new List<TrialCentralPair>();
        if (pairCsv != null)
        {
            var pairRows = Csv(pairCsv);
            if (pairRows.Count == 0 || !pairRows[0].SequenceEqual(new[] { "総括制御元", "総括制御先", "てこ条件(方向の場合)", "総括種類" }))
                throw new InvalidDataException("総括制御ペア一覧.csvの列構成が一致しません");
            foreach (var pair in pairRows.Skip(1).Where(r => r.ElementAtOrDefault(3) == "てこナシ"))
            {
                if (pair.Length != 4 || string.IsNullOrWhiteSpace(pair[0]) || string.IsNullOrWhiteSpace(pair[1]) || pair[2] != "" || pair[0] == pair[1])
                    throw new InvalidDataException("てこなし総括の正式な元・先・条件を確定できません");
                pairs.Add(new(pair[0], pair[1]));
            }
            if (pairs.GroupBy(p => p.Source).Any(g => g.Count() != 1) || pairs.GroupBy(p => p.Target).Any(g => g.Count() != 1)
                || pairs.Any(p => pairs.Any(q => q.Source == p.Target))) throw new InvalidDataException("てこなし総括の重複・多段対応は未対応です");
        }
        foreach (var table in tables)
        {
            string kind = "", start = "";
            var lines = Csv(table.Value);
            string Header(int column) => Regex.Replace(lines.FirstOrDefault()?.ElementAtOrDefault(column) ?? "", @"\s", "");
            if (Header(0) != "名称" || Header(5) != "番号")
                throw new InvalidDataException($"RendoTable/{table.Key}.csvの列構成が一致しません");
            for (int line = 1; line < lines.Count; line++)
            {
                var row = lines[line];
                string Cell(int n) => row.ElementAtOrDefault(n)?.Trim() ?? "";
                if (Cell(0) != "" && !Cell(0).StartsWith("同", StringComparison.Ordinal)) kind = Cell(0);
                if (Cell(5) != "") start = Cell(5);
                if (!kind.Contains("信号機", StringComparison.Ordinal) && !kind.Contains("入換標識", StringComparison.Ordinal)) continue;
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                string name = table.Key + "_" + start + (Cell(6).StartsWith("(", StringComparison.Ordinal) ? "" : Cell(6));
                string? error = null;
                var points = new Dictionary<string, int>(StringComparer.Ordinal);
                string text = Cell(7);
                if (!Regex.IsMatch(text, @"\A\s*(?:(?:[0-9]+|\([0-9]+\))\s*)*\z")) error = "直接鎖錠欄の条件式を一意に解釈できません";
                else foreach (Match match in Regex.Matches(text, @"\([0-9]+\)|[0-9]+"))
                {
                    bool reverse = match.Value.StartsWith("(", StringComparison.Ordinal);
                    if (!points.TryAdd(table.Key + "_W" + match.Value.Trim('(', ')'), reverse ? 1 : 0)) error = "直接鎖錠欄に転てつ器の重複があります";
                }
                var matches = lockRows.GetValueOrDefault(name) ?? Array.Empty<string[]>();
                if (matches.Length != 1) error = "進路.csvに一意の正式進路対応がありません";
                var tracks = matches.Length == 1 ? matches[0].Skip(1).Where(x => !string.IsNullOrWhiteSpace(x) && x != "なし").Distinct(StringComparer.Ordinal).ToArray() : Array.Empty<string>();
                // A signal associated with several routes cannot prove which route cleared.
                var signalNames = exclusiveSignals.GetValueOrDefault(name) ?? Array.Empty<string>();
                var sharedSignals = sharedSignalsByRoute.GetValueOrDefault(name) ?? Array.Empty<string>();
                result.Add(new(name, points, tracks, signalNames,
                    $"ローカル進路.csv・信号リスト.csv・RendoTable/{table.Key}.csv レコード{line + 1}（配備版は別途照合）", error) { Kind = Regex.Replace(kind, @"\s", ""), SharedSignals = sharedSignals });
            }
        }
        return new(result) { CentralPairs = pairs };
    }
    private static List<string[]> Csv(string text)
    {
        var rows = new List<string[]>();
        using var parser = new TextFieldParser(new StringReader(text)) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        try { while (!parser.EndOfData) rows.Add(parser.ReadFields()!); }
        catch (MalformedLineException e) { throw new InvalidDataException($"CSV行 {e.LineNumber}：引用符または列構成が不正です", e); }
        return rows;
    }
}
