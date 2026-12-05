#nullable enable
using System;
using System.Collections.Generic;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>進路名とNoに含まれる数字を数値順に比較する。</summary>
internal static class TrialNumberComparer
{
    public static IComparer<string> Instance { get; } = Comparer<string>.Create(Compare);

    /// <summary>数字の区間は値で、残りの文字は序数で比較する。</summary>
    private static int Compare(string? left, string? right)
    {
        if (left == null || right == null) return string.CompareOrdinal(left, right);
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            int order;
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                var a = ReadNumber(left, ref i);
                var b = ReadNumber(right, ref j);
                order = a.Length.CompareTo(b.Length);
                if (order == 0) order = a.SequenceCompareTo(b);
            }
            else order = left[i++].CompareTo(right[j++]);

            if (order != 0) return order;
        }
        return (left.Length - i).CompareTo(right.Length - j);
    }

    /// <summary>先頭のゼロを除いた数字の区間を取り出す。</summary>
    private static ReadOnlySpan<char> ReadNumber(string text, ref int index)
    {
        while (index < text.Length && text[index] == '0') index++;
        int start = index;
        while (index < text.Length && char.IsAsciiDigit(text[index])) index++;
        return text.AsSpan(start, index - start);
    }
}
