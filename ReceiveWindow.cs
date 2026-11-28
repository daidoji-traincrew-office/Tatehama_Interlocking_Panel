#nullable enable
using System;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel;

/// <summary>サーバー認証・受信JSONを独立して検証する画面。</summary>
public sealed class ReceiveWindow : Window
{
    private readonly ReceiveClient _client;
    private readonly bool _ownsClient;
    private readonly TextBox _server = new() { IsReadOnly = true, MinWidth = 400, Margin = new Thickness(4) };
    private readonly TextBlock _status = new() { Text = "未接続", Margin = new Thickness(8) };
    private readonly Button _connect = new() { Content = "認証して接続", Margin = new Thickness(4) };
    private readonly Button _disconnect = new() { Content = "切断", Margin = new Thickness(4) };
    private readonly TextBox _data = CreateViewer();
    private readonly TextBox _signals = CreateViewer();
    private readonly TextBlock _counts = new() { Margin = new Thickness(8) };
    private bool _closing;
    private bool _closed;

    /// <summary>設定済みURLの表示と接続操作、二種類のJSONビューを用意する。</summary>
    public ReceiveWindow() : this(new ReceiveClient(), true) { }

    /// <summary>共有クライアントを表示する。画面を閉じても通信は継続する。</summary>
    public ReceiveWindow(ReceiveClient client) : this(client, false) { }

    /// <summary>クライアントの所有権を指定して受信画面を構築する。</summary>
    private ReceiveWindow(ReceiveClient client, bool ownsClient)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _ownsClient = ownsClient;
        Title = WindowTitle.Create("通信受信検証");
        Width = 1000;
        Height = 750;
        WindowPositionStore.Track(this, () => "receive-debug");
        var root = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "サーバーURL" });
        header.Children.Add(_server);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_connect);
        buttons.Children.Add(_disconnect);
        buttons.Children.Add(_status);
        var refresh = new Button { Content = "受信データを更新", Margin = new Thickness(4) };
        refresh.Click += (sender, args) => RefreshSnapshot();
        buttons.Children.Add(refresh);
        header.Children.Add(buttons);
        header.Children.Add(_counts);
        root.Children.Add(header);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "ReceiveData", Content = _data });
        tabs.Items.Add(new TabItem { Header = "ReceiveSignalData", Content = _signals });
        root.Children.Add(tabs);
        Content = root;
        _server.Text = ServerAddress.SignalAddress;
        _connect.Click += OnConnect;
        _disconnect.Click += OnDisconnect;
        _client.StatusChanged += OnStatusChanged;
        _client.RunningChanged += OnRunningChanged;
        Closing += OnClosing;
        RefreshSnapshot();
    }

    /// <summary>整形した受信データを表示する読み取り専用欄。</summary>
    private static TextBox CreateViewer() => new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 13
    };

    /// <summary>指定URLで新しい認証と通信を始める。</summary>
    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(ServerAddress.SignalAddress, UriKind.Absolute, out var server))
        {
            _status.Text = "ServerAddress.csに接続先を設定してください";
            return;
        }
        _connect.IsEnabled = false;
        try
        {
            await _client.ConnectAsync(server);
        }
        catch (ArgumentException exception)
        {
            _status.Text = exception.Message;
            _connect.IsEnabled = !_closing;
        }
    }

    /// <summary>切断完了まで待ち、再接続操作を許可する。</summary>
    private async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        _connect.IsEnabled = false;
        _disconnect.IsEnabled = false;
        try { await _client.DisconnectAsync(); }
        finally
        {
            _connect.IsEnabled = !_closing;
            _disconnect.IsEnabled = !_closing;
        }
    }

    /// <summary>通信状態をUIスレッドに引き渡す。</summary>
    private void OnStatusChanged(string status)
    {
        if (!_closing) Dispatcher.BeginInvoke(() => _status.Text = status);
    }

    /// <summary>認証や接続中の二重起動を防ぐ。</summary>
    private void OnRunningChanged(bool running)
    {
        if (_closing) return;
        Dispatcher.BeginInvoke(() =>
        {
            _connect.IsEnabled = !running;
        });
    }

    /// <summary>画面を開いたときと更新操作時にだけ受信データを表示する。</summary>
    private void RefreshSnapshot()
    {
        if (_closing) return;
        var snapshot = _client.State.Snapshot;
        var options = new JsonSerializerOptions { WriteIndented = true };
        _data.Text = JsonSerializer.Serialize(snapshot.Data, options);
        _signals.Text = JsonSerializer.Serialize(snapshot.Signals, options);
        _counts.Text = $"表示時点の設備データ {snapshot.DataCount} 回 / 信号データ {snapshot.SignalCount} 回（手動更新）";
    }

    /// <summary>通信と認証ホストの終了を待ってから画面を閉じる。</summary>
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closed) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        _client.StatusChanged -= OnStatusChanged;
        _client.RunningChanged -= OnRunningChanged;
        if (_ownsClient) await _client.DisposeAsync();
        _closed = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
