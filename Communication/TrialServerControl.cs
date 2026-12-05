#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>試験用の司令員認証とサーバー指令の接続先を保持する。</summary>
internal sealed class TrialServerControl(Uri server) : IAsyncDisposable
{
    private static readonly HttpClient Http = new();
    private readonly AuthenticationSession authentication = new(server);

    /// <summary>通常盤と同じ認証ストアから認証を復元し、必要ならブラウザー認証を行う。</summary>
    public async Task AuthenticateAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await authentication.AuthenticateAsync(timeout.Token);
    }

    /// <summary>現在のユーザーの司令員権限をサーバーに照会する。</summary>
    public async Task<bool> IsCommanderAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server, "/me"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await authentication.GetAccessTokenAsync(timeout.Token));
        using var response = await Http.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        var identity = await response.Content.ReadFromJsonAsync<TrialIdentity>(cancellationToken: timeout.Token);
        return identity?.Role?.IsCommander ?? throw new InvalidDataException("司令員権限の応答を取得できませんでした。");
    }

    /// <summary>通常盤を切断しても試験開始時のサーバーを復旧できる指令接続を作る。</summary>
    public TrialServerSettings CreateSettings()
    {
        var hub = new HubConnectionBuilder().WithUrl(new Uri(server, "/hub/commander_table"), options =>
        {
            options.AccessTokenProvider = async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                return await authentication.GetAccessTokenAsync(timeout.Token);
            };
        }).Build();
        return new TrialServerSettings(hub);
    }

    /// <summary>試験用に保持した認証セッションを終了する。</summary>
    public ValueTask DisposeAsync() => authentication.DisposeAsync();

    /// <summary>ユーザー情報の権限欄。</summary>
    private sealed record TrialIdentity(TrialRole? Role);

    /// <summary>権限の有無と権限欄の欠落を区別する。</summary>
    private sealed record TrialRole(bool? IsCommander);
}
