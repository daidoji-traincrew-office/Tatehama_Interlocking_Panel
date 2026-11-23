#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using OpenIddict.Abstractions;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>既存ハブの受信契約を使い、キャンセル可能な再接続を行う。</summary>
public sealed class ReceiveClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _operations = new(1, 1);
    private HubConnection? _connection;
    private CancellationTokenSource? _cancellation;
    private Task? _worker;
    private Uri? _server;
    private bool _disposed;

    /// <summary>通信に依存しない受信ストア。</summary>
    public ReceiveState State { get; } = new();

    /// <summary>通信スレッドから接続状態を通知する。トークンや生の例外を含めない。</summary>
    public event Action<string>? StatusChanged;

    /// <summary>認証開始から通信終了までのセッション実行状態を通知する。</summary>
    public event Action<bool>? RunningChanged;

    /// <summary>操作を送信できる実接続状態。</summary>
    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    /// <summary>押下と解放を順番に送り、操作応答を受信ストアへ統合する。再送は行わない。</summary>
    public async Task<bool> SendOperationAsync(PanelOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var connection = _connection;
        if (_disposed || connection?.State != HubConnectionState.Connected) return false;
        await _operations.WaitAsync();
        try
        {
            if (_disposed || !ReferenceEquals(connection, _connection) || connection.State != HubConnectionState.Connected) return false;
            var response = await connection.InvokeAsync<JsonElement>(operation.Method, operation.Payload, _cancellation?.Token ?? CancellationToken.None);
            if (!ReferenceEquals(connection, _connection)) return false;
            State.AcceptOperationResponse(operation, response);
            return response.ValueKind == JsonValueKind.Object;
        }
        catch (Exception)
        {
            StatusChanged?.Invoke("操作を送信できませんでした");
            return false;
        }
        finally { _operations.Release(); }
    }

    /// <summary>一つの通信セッションを開始する。認証はワーカー内で実行する。</summary>
    public async Task ConnectAsync(Uri server)
    {
        if (server.Scheme != Uri.UriSchemeHttps && server.Scheme != Uri.UriSchemeHttp)
            throw new ArgumentException("HTTPまたはHTTPSのサーバーURLを指定してください", nameof(server));
        if (!string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment) || !string.IsNullOrEmpty(server.UserInfo))
            throw new ArgumentException("サーバーURLに認証情報・クエリ・フラグメントは指定できません", nameof(server));
        await _lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_worker is { IsCompleted: false }) return;
            if (_server != server)
            {
                State.Clear();
                _server = server;
            }
            _cancellation?.Dispose();
            _cancellation = new CancellationTokenSource();
            RunningChanged?.Invoke(true);
            _worker = RunAsync(server, _cancellation.Token);
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>認証後、一回ずつ接続を生成して再接続を直列化する。</summary>
    private async Task RunAsync(Uri server, CancellationToken cancellationToken)
    {
        try
        {
            await using var authentication = new AuthenticationSession(server);
            StatusChanged?.Invoke("ブラウザーで認証中");
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                await authentication.AuthenticateAsync(timeout.Token);
            }
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var token = await authentication.GetAccessTokenAsync(cancellationToken);
                    var endpoint = new Uri(server, "/hub/interlocking?access_token=" + Uri.EscapeDataString(token));
                    await using var connection = new HubConnectionBuilder().WithUrl(endpoint).Build();
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    connection.On<JsonElement>("ReceiveData", State.AcceptData);
                    connection.On<JsonElement>("ReceiveSignalData", State.AcceptSignals);
                    connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
                    StatusChanged?.Invoke("接続中");
                    await connection.StartAsync(cancellationToken);
                    _connection = connection;
                    StatusChanged?.Invoke("接続済み");
                    try { await closed.Task.WaitAsync(cancellationToken); }
                    finally { _connection = null; }
                }
                catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                {
                    StatusChanged?.Invoke("接続が拒否されました。認証し直してください");
                    return;
                }
                catch (OpenIddictExceptions.ProtocolException)
                {
                    StatusChanged?.Invoke("認証を更新できませんでした。認証し直してください");
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    StatusChanged?.Invoke("通信が切断されました。再接続待機中");
                }
                await Task.Delay(500, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            StatusChanged?.Invoke(cancellationToken.IsCancellationRequested ? "切断済み" : "認証がタイムアウトしました");
        }
        catch (Exception)
        {
            StatusChanged?.Invoke("認証または通信の初期化に失敗しました");
        }
        finally { RunningChanged?.Invoke(false); }
    }

    /// <summary>認証・再接続をキャンセルしてセッションの破棄まで待つ。</summary>
    public async Task DisconnectAsync()
    {
        await _lifecycle.WaitAsync();
        try { await StopAsync(); }
        finally { _lifecycle.Release(); }
    }

    /// <summary>ライフサイクルロック内でワーカーを終了する。</summary>
    private async Task StopAsync()
    {
        if (_cancellation != null) await _cancellation.CancelAsync();
        if (_worker != null) await _worker;
        _worker = null;
        _cancellation?.Dispose();
        _cancellation = null;
        StatusChanged?.Invoke("切断済み");
    }

    /// <summary>以降の接続を禁止し、終了処理を待つ。</summary>
    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            await StopAsync();
        }
        finally { _lifecycle.Release(); }
    }
}
