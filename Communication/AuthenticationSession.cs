#nullable enable
using System;
using System.IO;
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
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset _expiration;

    /// <summary>入力されたサーバーを発行者として認証ホストを構築する。</summary>
    public AuthenticationSession(Uri server)
    {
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

    /// <summary>ストアとホストを初期化し、ブラウザーから認証する。</summary>
    public async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DbContext>().Database.EnsureCreatedAsync(cancellationToken);
        await _host.StartAsync(cancellationToken);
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
        _expiration = result.BackchannelAccessTokenExpirationDate ?? DateTimeOffset.MinValue;
    }

    /// <summary>有効期限に余裕のあるアクセストークンを取得する。</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_expiration <= DateTimeOffset.UtcNow.AddMinutes(1) && !string.IsNullOrEmpty(_refreshToken))
        {
            var service = _host.Services.GetRequiredService<OpenIddictClientService>();
            var result = await service.AuthenticateWithRefreshTokenAsync(new()
            {
                CancellationToken = cancellationToken,
                RefreshToken = _refreshToken
            });
            _accessToken = result.AccessToken;
            _expiration = result.AccessTokenExpirationDate ?? DateTimeOffset.MinValue;
            _refreshToken = result.RefreshToken ?? _refreshToken;
        }
        if (string.IsNullOrEmpty(_accessToken)) throw new InvalidOperationException("アクセストークンを取得できませんでした");
        return _accessToken;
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
