#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>試験のために変更したサーバー設定と、その復旧状態を管理する。</summary>
internal sealed class TrialServerSettings(HubConnection hub) : IAsyncDisposable
{
    private const int Off = 0;
    private const int Private = 1;
    private const int Public = 2;
    private const int TrialSwitchMoveTime = 50;
    private const int DefaultSwitchMoveTime = 5000;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);
    private bool restoreSwitchTime;
    private bool restoreServerMode;

    /// <summary>サーバー設定の復旧が残っているかを取得する。</summary>
    public bool NeedsRestore => restoreSwitchTime || restoreServerMode;

    /// <summary>試験用の転換時間を設定し、定時処理をOFFからPrivateに変更したかを返す。</summary>
    public async Task<bool> ApplyAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(CommandTimeout);
        await hub.StartAsync(timeout.Token);
        int mode = await hub.InvokeAsync<int>("GetServerMode", timeout.Token);
        if (mode is not (Off or Private or Public))
            throw new InvalidOperationException("定時処理の状態を確認できませんでした。");

        token.ThrowIfCancellationRequested();
        // 応答を受け取れなかった場合も、サーバー側で設定済みの可能性がある。
        restoreSwitchTime = true;
        await SetAsync("SetSwitchMoveTime", TrialSwitchMoveTime);

        token.ThrowIfCancellationRequested();
        if (mode != Off) return false;
        restoreServerMode = true;
        await SetAsync("SetServerMode", Private);
        return true;
    }

    /// <summary>試験の中止状態から独立して設定を復旧し、残った項目を返す。</summary>
    public async Task<string[]> RestoreAsync()
    {
        var failures = new List<string>();
        if (restoreSwitchTime)
        {
            restoreSwitchTime = !await TryRestoreAsync("SetSwitchMoveTime", DefaultSwitchMoveTime);
            if (restoreSwitchTime) failures.Add("転てつ機の転換時間を5000ミリ秒に戻せませんでした。");
        }
        if (restoreServerMode)
        {
            restoreServerMode = !await TryRestoreAsync("SetServerMode", Off);
            if (restoreServerMode) failures.Add("定時処理をOFFに戻せませんでした。");
        }
        return failures.ToArray();
    }

    /// <summary>指令送信後は応答まで待ち、途中で中止された場合はその後に復旧する。</summary>
    private async Task SetAsync(string method, int value)
    {
        using var timeout = new CancellationTokenSource(CommandTimeout);
        await hub.InvokeAsync(method, value, timeout.Token);
    }

    /// <summary>受信接続が切れていても、同じサーバーへの指令を再試行する。</summary>
    private async Task<bool> TryRestoreAsync(string method, int value)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(CommandTimeout);
                if (hub.State == HubConnectionState.Disconnected) await hub.StartAsync(timeout.Token);
                await hub.InvokeAsync(method, value, timeout.Token);
                return true;
            }
            catch (Exception) { }
        }
        return false;
    }

    /// <summary>試験用の指令接続を閉じる。</summary>
    public ValueTask DisposeAsync() => hub.DisposeAsync();
}
