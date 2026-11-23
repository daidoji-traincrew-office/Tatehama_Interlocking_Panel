using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>列番窓の文字パターンをJSONで管理する。</summary>
    public sealed class NumberWindowCharacterPatterns
    {
        private Dictionary<string, string[]> characters = new(StringComparer.Ordinal);
        private string[] fallback = Enumerable.Repeat("00000", 7).ToArray();
        /// <summary>実行フォルダーの標準パターンJSON。</summary>
        public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "NumberWindowCharacters.json");
        /// <summary>標準JSONの初回読み込みエラー。成功時はnull。</summary>
        public static Exception DefaultLoadError { get; private set; }
        /// <summary>検証表示と文字表示で共用するパターン。</summary>
        public static NumberWindowCharacterPatterns Default { get; } = LoadDefault();
        /// <summary>登録された文字の一覧。</summary>
        public IReadOnlyList<string> Characters => characters.Keys.OrderBy(value => value, StringComparer.Ordinal).ToArray();

        /// <summary>空の文字集合と消灯の未定義パターンで作る。</summary>
        public NumberWindowCharacterPatterns() { }

        /// <summary>組込初期値へ標準JSONを読み重ね、失敗時は初期値を保持する。</summary>
        private static NumberWindowCharacterPatterns LoadDefault()
        {
            var result = new NumberWindowCharacterPatterns();
            using (var resource = typeof(NumberWindowCharacterPatterns).Assembly.GetManifestResourceStream("Tatehama_Interlocking_Panel.NumberWindowCharacters.json"))
            using (var reader = new StreamReader(resource, Encoding.UTF8)) result.LoadJson(reader.ReadToEnd());
            try
            {
                result.Load(DefaultPath);
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException || exception is JsonException || exception is UnauthorizedAccessException)
            {
                DefaultLoadError = exception;
            }
            return result;
        }

        /// <summary>文字または未定義パターンのコピーを取得する。nullは未定義パターン。</summary>
        public string[] GetRows(string character)
        {
            return (string[])(character != null && characters.TryGetValue(character, out var rows) ? rows : fallback).Clone();
        }

        /// <summary>検証した文字パターンを登録する。nullは未定義パターン。</summary>
        public void SetRows(string character, string[] rows)
        {
            ValidateRows(rows);
            if (character == null) fallback = (string[])rows.Clone();
            else
            {
                ValidateCharacter(character);
                characters[character] = (string[])rows.Clone();
            }
        }

        /// <summary>登録文字を削除する。</summary>
        public void Remove(string character) => characters.Remove(character);

        /// <summary>文字列をUnicodeスカラー単位で最大8桁の表示配列へ変換する。</summary>
        public bool[,,] CreatePattern(string text)
        {
            var result = new bool[8, 7, 5];
            int digit = 0;
            foreach (var rune in (text ?? "").EnumerateRunes())
            {
                if (digit == 8) break;
                if (rune.Value != ' ')
                {
                    var rows = GetRows(rune.ToString());
                    for (int row = 0; row < 7; row++)
                        for (int column = 0; column < 5; column++) result[digit, row, column] = rows[row][column] == '1';
                }
                digit++;
            }
            return result;
        }

        /// <summary>列番の先頭を最低1桁、数字を最低4桁に空白補完し、先頭8桁を表示配列へ変換する。</summary>
        public bool[,,] CreateTrainNumberPattern(string text)
        {
            var runes = (text ?? "").EnumerateRunes().ToArray();
            int numberStart = Array.FindIndex(runes, rune => rune.Value >= '0' && rune.Value <= '9');
            if (numberStart < 0) numberStart = runes.Length;
            int numberEnd = numberStart;
            while (numberEnd < runes.Length && runes[numberEnd].Value >= '0' && runes[numberEnd].Value <= '9') numberEnd++;

            var formatted = new StringBuilder();
            for (int digit = 0; digit < numberStart; digit++) formatted.Append(runes[digit].ToString());
            if (numberStart == 0) formatted.Append(' ');
            int numberLength = numberEnd - numberStart;
            formatted.Append(' ', Math.Max(0, 4 - numberLength));
            for (int digit = numberStart; digit < runes.Length; digit++) formatted.Append(runes[digit].ToString());
            return CreatePattern(formatted.ToString());
        }

        /// <summary>JSON全体を検証してから既存データを置き換える。</summary>
        public void Load(string path)
        {
            LoadJson(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>JSONを検証してから文字集合を置き換える。</summary>
        private void LoadJson(string json)
        {
            var data = JsonSerializer.Deserialize<PatternFile>(json);
            if (data?.Characters == null || data.Fallback == null) throw new InvalidDataException("CharactersとFallbackが必要です。");
            ValidateRows(data.Fallback);
            foreach (var entry in data.Characters)
            {
                ValidateCharacter(entry.Key);
                ValidateRows(entry.Value);
            }
            characters = new Dictionary<string, string[]>(data.Characters, StringComparer.Ordinal);
            fallback = data.Fallback;
        }

        /// <summary>同じフォルダーの一時ファイルから置換してJSONを保存する。</summary>
        public void Save(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath), "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                string json = JsonSerializer.Serialize(new PatternFile { Characters = characters, Fallback = fallback }, new JsonSerializerOptions { WriteIndented = true });
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                File.Move(temporaryPath, fullPath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        /// <summary>1文字の有効なUnicodeスカラーだけを受け付ける。</summary>
        private static void ValidateCharacter(string character)
        {
            if (string.IsNullOrEmpty(character) || !Rune.TryGetRuneAt(character, 0, out var rune) || rune.Utf16SequenceLength != character.Length)
                throw new InvalidDataException("文字キーはUnicodeの1文字で指定してください。");
        }

        /// <summary>7行×5列の0と1を検証する。</summary>
        private static void ValidateRows(string[] rows)
        {
            if (rows == null || rows.Length != 7 || rows.Any(row => row == null || row.Length != 5 || row.Any(value => value != '0' && value != '1')))
                throw new InvalidDataException("パターンは0と1からなる5桁の文字列を7行指定してください。");
        }

        /// <summary>JSONファイルの保存形式。</summary>
        private sealed class PatternFile
        {
            /// <summary>文字ごとの7行パターン。</summary>
            public Dictionary<string, string[]> Characters { get; set; }
            /// <summary>未定義文字の7行パターン。</summary>
            public string[] Fallback { get; set; }
        }
    }
}
