#nullable enable
using System;
using System.IO;
using System.Text.Json;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>入力した接続先だけをユーザー専用領域に保存する。</summary>
public static class ConnectionSettings
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tatehama_Interlocking_Panel");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "connection.json");

    /// <summary>前回の接続先を復元する。未設定・破損・読込不可の場合は空欄にする。</summary>
    public static string Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return string.Empty;
            using var document = JsonDocument.Parse(File.ReadAllText(FilePath));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("Server", out var server) && server.ValueKind == JsonValueKind.String
                ? server.GetString() ?? string.Empty : string.Empty;
        }
        catch (IOException) { return string.Empty; }
        catch (UnauthorizedAccessException) { return string.Empty; }
        catch (JsonException) { return string.Empty; }
    }

    /// <summary>接続先を保存する。認証トークンは含めない。</summary>
    public static bool Save(Uri server)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(new { Server = server.AbsoluteUri }));
                File.Move(temporary, FilePath, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
