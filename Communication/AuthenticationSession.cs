#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Client;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>専用ストアとホストでOpenID Connectの認証状態を管理する。</summary>
public sealed class AuthenticationSession : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly RefreshTokenStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset? _expiration;

    /// <summary>入力されたサーバーを発行者として認証ホストを構築する。</summary>
    public AuthenticationSession(Uri server)
    {
        _store = new RefreshTokenStore(server);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tatehama_Interlocking_Panel");
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "authentication.sqlite3");
        _host = new HostBuilder().ConfigureLogging(logging => logging.ClearProviders()).ConfigureServices(services =>
        {
            services.AddDbContext<DbContext>(options =>
            {
                options.UseSqlite($"Data Source={database}");
                options.UseOpenIddict();
            });
            services.AddOpenIddict()
                .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<DbContext>())
                .AddClient(options =>
                {
                    options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                    options.AddDevelopmentEncryptionCertificate().AddDevelopmentSigningCertificate();
                    options.UseSystemIntegration();
                    options.UseSystemNetHttp().SetProductInformation(typeof(AuthenticationSession).Assembly);
                    options.AddRegistration(new OpenIddictClientRegistration
                    {
                        Issuer = server,
                        ClientId = "MultiATS_Client",
                        RedirectUri = new Uri("/", UriKind.Relative)
                    });
                });
        }).Build();
    }

    /// <summary>ストアとホストを初期化し、保存済みの認証を復元する。未保存・失効時はブラウザーから認証する。</summary>
    public async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DbContext>().Database.EnsureCreatedAsync(cancellationToken);
        await _host.StartAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var tokenLock = await _store.AcquireAsync(cancellationToken);
            if (await RefreshAsync(cancellationToken)) return;
            await AuthenticateInteractivelyAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>ブラウザー認証の結果を受け取り、更新トークンを先に永続化する。</summary>
    private async Task AuthenticateInteractivelyAsync(CancellationToken cancellationToken)
    {
        var service = _host.Services.GetRequiredService<OpenIddictClientService>();
        var challenge = await service.ChallengeInteractivelyAsync(new()
        {
            CancellationToken = cancellationToken,
            Scopes = [OpenIddictConstants.Scopes.OfflineAccess]
        });
        var result = await service.AuthenticateInteractivelyAsync(new()
        {
            CancellationToken = cancellationToken,
            Nonce = challenge.Nonce
        });
        _accessToken = result.BackchannelAccessToken;
        _refreshToken = result.RefreshToken;
        _expiration = result.BackchannelAccessTokenExpirationDate;
        await SaveRefreshTokenAsync(cancellationToken);
    }

    /// <summary>有効期限に余裕のあるアクセストークンを取得する。</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_expiration == null || _expiration <= DateTimeOffset.UtcNow.AddMinutes(1))
            {
                await using var tokenLock = await _store.AcquireAsync(cancellationToken);
                await RefreshAsync(cancellationToken);
            }
            if (string.IsNullOrEmpty(_accessToken) || _expiration <= DateTimeOffset.UtcNow)
                throw new OpenIddictExceptions.ProtocolException("有効なアクセストークンを取得できませんでした");
            return _accessToken;
        }
        finally { _gate.Release(); }
    }

    /// <summary>排他中に最新の保存値を読み直して更新し、失効時だけ認証情報を削除する。</summary>
    private async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        _refreshToken = _store.Load();
        if (string.IsNullOrEmpty(_refreshToken)) return false;
        try
        {
            var service = _host.Services.GetRequiredService<OpenIddictClientService>();
            var result = await service.AuthenticateWithRefreshTokenAsync(new()
            {
                CancellationToken = cancellationToken,
                RefreshToken = _refreshToken
            });
            _refreshToken = string.IsNullOrEmpty(result.RefreshToken) ? _refreshToken : result.RefreshToken;
            _accessToken = result.AccessToken;
            _expiration = result.AccessTokenExpirationDate;
            await SaveRefreshTokenAsync(cancellationToken);
            return true;
        }
        catch (OpenIddictExceptions.ProtocolException exception) when
            (exception.Error is OpenIddictConstants.Errors.InvalidGrant or OpenIddictConstants.Errors.AccessDenied)
        {
            _store.Delete();
            _refreshToken = null;
            _accessToken = null;
            _expiration = null;
            return false;
        }
    }

    /// <summary>rollingトークンの保存を排他を保って再試行し、中断時は古い保存値の再利用を防ぐ。</summary>
    private async Task SaveRefreshTokenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_refreshToken))
        {
            _store.Delete();
            return;
        }
        while (true)
        {
            try
            {
                _store.Save(_refreshToken);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken); }
                catch (OperationCanceledException)
                {
                    _store.Delete();
                    throw;
                }
            }
        }
    }

    /// <summary>認証ホストとストアの接続を終了する。</summary>
    public async ValueTask DisposeAsync()
    {
        try { await _host.StopAsync(); }
        finally
        {
            if (_host is IAsyncDisposable disposable) await disposable.DisposeAsync();
            else _host.Dispose();
        }
    }
}
