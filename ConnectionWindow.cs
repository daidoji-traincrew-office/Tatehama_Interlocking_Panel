#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel;

/// <summary>全駅で共有するサーバー通信の接続と切断を行う。</summary>
public sealed class ConnectionWindow : Window
{
    private readonly ReceiveClient _client;
    private readonly TextBlock _status = new() { Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private readonly Button _connect = new() { Content = "認証して接続", MinWidth = 120, Margin = new Thickness(4) };
    private readonly Button _disconnect = new() { Content = "切断", MinWidth = 100, Margin = new Thickness(4) };
    private bool _busy;
    private bool _closed;

    /// <summary>共有通信の現在の状態と接続操作を表示する。</summary>
    public ConnectionWindow(ReceiveClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Title = WindowTitle.Create("接続・切断");
        Width = 540;
        Height = 230;
        MinWidth = 400;
        MinHeight = 200;
        WindowPositionStore.Track(this, () => "connection");
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock { Text = "サーバーURL", Margin = new Thickness(4) });
        root.Children.Add(new TextBox { Text = ServerAddress.SignalAddress, IsReadOnly = true, Margin = new Thickness(4) });
        root.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_connect);
        buttons.Children.Add(_disconnect);
        root.Children.Add(buttons);
        Content = root;
        _status.Text = _client.Status;
        UpdateButtons();
        _connect.Click += OnConnect;
        _disconnect.Click += OnDisconnect;
        _client.StatusChanged += OnStatusChanged;
        _client.RunningChanged += OnRunningChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _client.StatusChanged -= OnStatusChanged;
            _client.RunningChanged -= OnRunningChanged;
        };
    }

    /// <summary>設定済みサーバーへ認証して共有通信を開始する。</summary>
    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(ServerAddress.SignalAddress, UriKind.Absolute, out var server))
        {
            _status.Text = "ServerAddress.csに接続先を設定してください";
            return;
        }
        _busy = true;
        UpdateButtons();
        try { await _client.ConnectAsync(server); }
        catch (ArgumentException exception) { if (!_closed) _status.Text = exception.Message; }
        finally
        {
            _busy = false;
            if (!_closed) UpdateButtons();
        }
    }

    /// <summary>認証や再接続の待機を含む共有通信の終了を待つ。</summary>
    private async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        _busy = true;
        UpdateButtons();
        try { await _client.DisconnectAsync(); }
        finally
        {
            _busy = false;
            if (!_closed) UpdateButtons();
        }
    }

    /// <summary>通信状態を画面のスレッドへ反映する。</summary>
    private void OnStatusChanged(string status)
    {
        Dispatcher.BeginInvoke(new Action(() => { if (!_closed) _status.Text = status; }));
    }

    /// <summary>認証中と通信中の接続操作を制限する。</summary>
    private void OnRunningChanged(bool running)
    {
        Dispatcher.BeginInvoke(new Action(() => { if (!_closed) UpdateButtons(); }));
    }

    /// <summary>操作の終了待ちと通信の実行状態に合わせてボタンを切り替える。</summary>
    private void UpdateButtons()
    {
        _connect.IsEnabled = !_busy && !_client.IsRunning;
        _disconnect.IsEnabled = !_busy && _client.IsRunning;
    }
}
