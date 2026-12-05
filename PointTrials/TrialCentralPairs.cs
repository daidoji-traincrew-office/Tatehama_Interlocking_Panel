#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>正式なてこなし総括の操作元と制御先を読み込む。</summary>
public static class TrialCentralPairs
{
    /// <summary>未作成の対応表は空として扱い、既存の試験定義を維持する。</summary>
    public static async Task<IReadOnlyList<TrialCentralPair>> LoadAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return File.Exists(path) ? Parse(await LocalTsvInput.ReadTextAsync(path, token)) : Array.Empty<TrialCentralPair>();
    }

    /// <summary>同駅の完全な進路名の一対一対応を読み、重複や多段総括は拒否する。</summary>
    public static IReadOnlyList<TrialCentralPair> Parse(string text)
    {
        var result = new List<TrialCentralPair>();
        using var reader = new StringReader(text);
        string? line;
        bool header = false;
        int number = 0;
        while ((line = reader.ReadLine()) != null)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.Split('\t').Select(c => c.Trim()).ToArray();
            if (cells.Length != 2) throw new InvalidDataException($"総括対応TSV {number}行：総括制御元と総括制御先の2列が必要です");
            if (!header)
            {
                if (!cells.SequenceEqual(new[] { "総括制御元", "総括制御先" })) throw new InvalidDataException("総括対応TSVの見出しが一致しません");
                header = true;
                continue;
            }
            int sourceSeparator = cells[0].IndexOf('_'), targetSeparator = cells[1].IndexOf('_');
            if (sourceSeparator <= 0 || targetSeparator <= 0 || sourceSeparator == cells[0].Length - 1 || targetSeparator == cells[1].Length - 1
                || cells.Any(c => c.Any(char.IsWhiteSpace)) || cells[0][..sourceSeparator] != cells[1][..targetSeparator] || cells[0] == cells[1])
                throw new InvalidDataException($"総括対応TSV {number}行：同駅の完全な進路名が必要です");
            result.Add(new(cells[0], cells[1]));
        }
        if (!header) throw new InvalidDataException("総括対応TSVに見出しがありません");
        if (result.GroupBy(p => p.Source).Any(g => g.Count() != 1) || result.GroupBy(p => p.Target).Any(g => g.Count() != 1)
            || result.Any(p => result.Any(q => q.Source == p.Target))) throw new InvalidDataException("総括対応TSVの重複・多段対応は未対応です");
        return result;
    }
}
