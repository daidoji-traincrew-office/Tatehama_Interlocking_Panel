#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Tatehama_Interlocking_Panel.PointTrials;

public sealed record TrialInputError(int Row, int Column, string Reason)
{
    public override string ToString() => $"TSV行 {Row}" + (Column > 0 ? $" / 列 {Column}" : "") + "：" + Reason;
}
public sealed record PastedPoint(int Column, string Name, int State);
public sealed record PastedTrialRow(int Row, string Station, string Number, IReadOnlyList<string> Cells,
    IReadOnlyList<string?> RouteCells, IReadOnlyList<PastedPoint> Points);
public sealed record PastedTrialTable(IReadOnlyList<PastedTrialRow> Rows, IReadOnlyList<TrialInputError> Errors, int SeparatorCount)
{
    public bool IsValid => Errors.Count == 0 && Rows.Count > 0;
    /// <summary>駅・No・進路3枠を読み込み、従来の転てつ器列も受け入れる。</summary>
    public static PastedTrialTable Parse(string text)
    {
        var errors = new List<TrialInputError>();
        var rows = new List<PastedTrialRow>();
        if (text.Length > 5 * 1024 * 1024) return new(rows, new[] { new TrialInputError(1, 0, "TSVデータは5MB以下にしてください") }, 0);
        var records = Split(text, errors);
        int separators = 0; bool first = true;
        for (int index = 0; index < records.Count; index++)
        {
            var cells = records[index].Select(c => c.Trim()).ToArray();
            string Cell(int n) => n < cells.Length ? cells[n] : "";
            bool None(string s) => s.Length == 0 || s == "なし";
            bool separator = Cell(0) == "" && Cell(1) == "" && Enumerable.Range(2, 3).All(n => None(Cell(n))) && cells.Skip(5).All(c => c == "");
            if (separator) { separators++; continue; }
            int row = index + 1;
            if (first && Cell(1) == "No" && Cell(2) == "進路名①" && Cell(3) == "進路名②" && Cell(4) == "進路名③")
            {
                first = false;
                if (Cell(0) is not ("" or "駅コード") || (Cell(5) != "" && Cell(5) != "制御される転てつ器") || cells.Skip(6).Any(c => c != ""))
                    errors.Add(new(row, 1, "見出しの列構成が一致しません"));
                continue;
            }
            first = false;
            if (cells.Length < 5) errors.Add(new(row, cells.Length + 1, "A列の駅コードからE列の進路名③まで含めて保存してください"));
            if (!Regex.IsMatch(Cell(0), @"\A[A-Za-z][A-Za-z0-9]*\z")) errors.Add(new(row, 1, "駅コードがありません、または形式が不正です（上の行から補完しません）"));
            if (!Regex.IsMatch(Cell(1), @"\A[0-9]+\z")) errors.Add(new(row, 2, "Noがありません、または整数ではありません"));
            if (records[index].Any(c => c.Contains('\n') || c.Contains('\r') || c.Contains('\t'))) errors.Add(new(row, 0, "セル内の改行・タブは設備名として扱えません"));
            var routes = new string?[3];
            for (int i = 0; i < 3; i++)
            {
                if (None(Cell(i + 2))) continue;
                routes[i] = Cell(i + 2);
                if (!routes[i]!.StartsWith(Cell(0) + "_", StringComparison.Ordinal) || routes[i]!.Any(char.IsWhiteSpace))
                    errors.Add(new(row, i + 3, "進路名が駅コードと一致しません、または空白を含みます"));
            }
            var points = new List<PastedPoint>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 5; i < cells.Length; i++)
            {
                if (cells[i] == "") continue;
                var match = Regex.Match(cells[i], @"\A([0-9]+)([NR])\z");
                if (!match.Success) { errors.Add(new(row, i + 1, "転てつ器は番号とN/Rで指定してください")); continue; }
                string name = Cell(0) + "_W" + match.Groups[1].Value;
                if (!names.Add(name)) errors.Add(new(row, i + 1, "同じ転てつ器の指定が重複しています"));
                points.Add(new(i + 1, name, match.Groups[2].Value == "N" ? 0 : 1));
            }
            rows.Add(new(row, Cell(0), Cell(1), records[index].ToArray(), routes, points));
        }
        if (rows.Count == 0) errors.Add(new(1, 0, "No付きの試験行がありません"));
        return new(rows, errors, separators);
    }

    // Excel/Sheets TSV: preserve empty cells and quoted delimiters; never split on whitespace.
    private static List<List<string>> Split(string text, List<TrialInputError> errors)
    {
        var result = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder();
        bool quoted = false, closed = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else { quoted = false; closed = true; } }
                else cell.Append(c);
                continue;
            }
            if (c == '"' && cell.Length == 0 && !closed) { quoted = true; continue; }
            if (c == '\t' || c == '\r' || c == '\n')
            {
                row.Add(cell.ToString()); cell.Clear(); closed = false;
                if (c != '\t') { result.Add(row); row = new(); if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; }
                continue;
            }
            if (closed) { errors.Add(new(result.Count + 1, row.Count + 1, "引用符の後にタブまたは改行以外があります")); closed = false; }
            cell.Append(c);
        }
        if (quoted) errors.Add(new(result.Count + 1, row.Count + 1, "引用符が閉じていません"));
        if (cell.Length > 0 || row.Count > 0 || closed) { row.Add(cell.ToString()); result.Add(row); }
        return result;
    }
}
