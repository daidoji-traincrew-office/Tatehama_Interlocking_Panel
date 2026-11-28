#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>サーバーごとの更新トークンを現在のWindowsユーザーで暗号化して保存する。</summary>
internal sealed class RefreshTokenStore
{
    private readonly string _path;

    /// <summary>発行者URLを識別子に使い、アプリ専用の保存先を決める。</summary>
    public RefreshTokenStore(Uri server)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tatehama_Interlocking_Panel");
        var identifier = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri)));
        _path = Path.Combine(directory, $"refresh-{identifier}.dat");
    }

    /// <summary>読込からサーバー更新・保存までをプロセス間で直列化する。終了時はOSが解放する。</summary>
    public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    /// <summary>保存済みトークンを復号する。ファイル欠損や破損、別ユーザーのデータは未保存として扱う。</summary>
    public string? Load()
    {
        try
        {
            var token = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.CurrentUser));
            return string.IsNullOrEmpty(token) ? null : token;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>暗号化した内容を同一ディレクトリに書き、完成したファイルへアトミックに置き換える。</summary>
    public void Save(string token)
    {
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>サーバーに無効と判定された更新トークンを削除する。呼出側で排他を保持する。</summary>
    public void Delete() => File.Delete(_path);
}
