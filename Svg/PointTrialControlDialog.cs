#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

/// <summary>試験開始前に駅扱への切替を確認し、定時受信による切替完了を待つ。</summary>
internal sealed class PointTrialControlDialog : Window
{
    private readonly ITrialPanel panel;
    private readonly ITrialStationControlPanel control;
    private readonly string station;
    private readonly long epoch;
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
    private readonly Button yes = new() { Content = "はい", MinWidth = 80, Margin = new Thickness(6) };
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>開始できなかった理由を取得する。</summary>
    public string FailureReason { get; private set; } = "駅扱への切替を中止しました。";

    /// <summary>通常盤の手動操作を妨げない確認窓を作成する。</summary>
    public PointTrialControlDialog(ITrialPanel panel, ITrialStationControlPanel control, string station)
    {
        this.panel = panel;
        this.control = control;
        this.station = station;
        epoch = panel.Current.Epoch;
        Title = "駅扱への切替確認";
        Width = 420; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        message.Text = $"{station}は集中状態です。駅扱に切り替えて試験を開始しますか？\n通常盤から手動で駅扱へ切り替えることもできます。";
        var root = new StackPanel();
        root.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var no = new Button { Content = "いいえ", MinWidth = 80, Margin = new Thickness(6) };
        buttons.Children.Add(yes); buttons.Children.Add(no); root.Children.Add(buttons); Content = root;
        yes.Click += async (_, _) => await RequestAsync();
        no.Click += (_, _) => Finish(false);
        Closed += (_, _) => { completion.TrySetResult(false); lifetime.Cancel(); };
    }

    /// <summary>確認窓を非モーダルで表示し、自動または手動の駅扱切替を待つ。</summary>
    public async Task<bool> WaitAsync(CancellationToken token)
    {
        panel.Received += Received;
        using var registration = token.Register(() => Dispatcher.BeginInvoke(new Action(() => Finish(false))));
        try
        {
            CheckState();
            if (!completion.Task.IsCompleted) Show();
            return await completion.Task;
        }
        finally
        {
            panel.Received -= Received;
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }

    /// <summary>受信通知をUIスレッドへ渡して接続と駅扱を確認する。</summary>
    private void Received(TrialFrame frame)
    {
        Dispatcher.BeginInvoke(new Action(CheckState));
    }

    /// <summary>接続が継続し、選択駅が駅扱になった場合だけ試験開始を許可する。</summary>
    private void CheckState()
    {
        if (completion.Task.IsCompleted) return;
        var current = panel.Current;
        if (!current.Connected || current.Epoch != epoch)
            Finish(false, "接続が変わったため、試験開始を中止しました。");
        else if (control.IsStationControl(station) == true) Finish(true);
    }

    /// <summary>切替操作を送り、10秒以内の駅扱受信を待つ。</summary>
    private async Task RequestAsync()
    {
        if (!yes.IsEnabled || completion.Task.IsCompleted) return;
        yes.IsEnabled = false;
        message.Text = $"{station}の駅扱への切替を待っています。";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            CheckState();
            if (completion.Task.IsCompleted) return;
            if (!await control.RequestStationControlAsync(station, timeout.Token).WaitAsync(timeout.Token))
            { Finish(false, "駅扱への切替操作に失敗しました。"); return; }
            CheckState();
            await completion.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!completion.Task.IsCompleted) Finish(false, "10秒以内に駅扱への切替を確認できませんでした。");
        }
        catch (Exception)
        {
            if (!completion.Task.IsCompleted) Finish(false, "駅扱への切替操作に失敗しました。");
        }
    }

    /// <summary>確認結果を確定して確認窓を閉じる。</summary>
    private void Finish(bool accepted, string? reason = null)
    {
        if (reason != null) FailureReason = reason;
        if (!completion.TrySetResult(accepted)) return;
        lifetime.Cancel();
        Close();
    }
}
