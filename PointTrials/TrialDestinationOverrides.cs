#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>進路名から決められない着点の対応表を読む。</summary>
public static class TrialDestinationOverrides
{
    /// <summary>同梱データを読み込む。未作成の対応表は空として扱う。</summary>
    public static async Task<IReadOnlyDictionary<string, string?>> LoadAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(path)) return new Dictionary<string, string?>(StringComparer.Ordinal);
        return Parse(await LocalTsvInput.ReadTextAsync(path, token));
    }

    /// <summary>完全な進路名と着点設備名を読み、「なし」は着点なしとして保持する。</summary>
    public static IReadOnlyDictionary<string, string?> Parse(string text)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        using var reader = new StringReader(text);
        string? line;
        int number = 0;
        bool header = false;
        while ((line = reader.ReadLine()) != null)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.Split('\t');
            if (cells.Length != 2) throw new InvalidDataException($"着点対応TSV {number}行：進路名と着点名の2列で指定してください");
            string route = cells[0].Trim(), destination = cells[1].Trim();
            if (!header)
            {
                if (route != "進路名" || destination != "着点名")
                    throw new InvalidDataException($"着点対応TSV {number}行：見出しは進路名・着点名で指定してください");
                header = true;
                continue;
            }
            if (!IsEquipmentName(route))
                throw new InvalidDataException($"着点対応TSV {number}行：完全な進路名を指定してください");
            if (destination.Length == 0 || (destination != "なし" && !IsEquipmentName(destination)))
                throw new InvalidDataException($"着点対応TSV {number}行：完全な着点設備名、または「なし」を指定してください");
            if (!result.TryAdd(route, destination == "なし" ? null : destination))
                throw new InvalidDataException($"着点対応TSV {number}行：進路名が重複しています（{route}）");
        }
        if (!header) throw new InvalidDataException("着点対応TSVに見出しがありません");
        return result;
    }

    /// <summary>駅コードを含み、空白のない設備名かを返す。</summary>
    private static bool IsEquipmentName(string value)
    {
        int separator = value.IndexOf('_');
        if (separator <= 0 || separator == value.Length - 1) return false;
        foreach (char character in value) if (char.IsWhiteSpace(character)) return false;
        return true;
    }
}
