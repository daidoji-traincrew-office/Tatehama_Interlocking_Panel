using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tatehama_Interlocking_Panel.Communication;
using Xunit;

/// <summary>試験中のサーバー設定と終了時の復元を実際の通信で確認する。</summary>
public sealed class TrialServerSettingsTests
{
    /// <summary>既存の公開範囲を維持し、転換時間だけを変更して復元する。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ExistingModeIsPreserved(int mode)
    {
        await using var fixture = Fixture.Create(mode);
        await using var settings = new TrialServerSettings(fixture.Connection);

        Assert.False(await settings.ApplyAsync(TestContext.Current.CancellationToken));
        Assert.True(settings.NeedsRestore);
        Assert.Equal(new[] { "GetServerMode", "SetSwitchMoveTime:50" }, fixture.State.Calls.ToArray());
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
        Assert.Equal(new[] { "GetServerMode", "SetSwitchMoveTime:50", "SetSwitchMoveTime:5000" }, fixture.State.Calls.ToArray());
    }

    /// <summary>停止中だけ非公開に変更し、終了時に停止へ戻す。</summary>
    [Fact]
    public async Task OffModeIsTemporarilyPrivate()
    {
        await using var fixture = Fixture.Create(0);
        await using var settings = new TrialServerSettings(fixture.Connection);

        Assert.True(await settings.ApplyAsync(TestContext.Current.CancellationToken));
        Assert.True(settings.NeedsRestore);
        Assert.Equal(new[] { "GetServerMode", "SetSwitchMoveTime:50", "SetServerMode:1" }, fixture.State.Calls.ToArray());
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
        Assert.Contains("SetSwitchMoveTime:5000", fixture.State.Calls);
        Assert.Contains("SetServerMode:0", fixture.State.Calls);
        Assert.Equal(5, fixture.State.Calls.Count);
    }

    /// <summary>適用途中の失敗後も、変更を試みた設定を復元する。</summary>
    [Fact]
    public async Task FailedApplyStillRestoresAttemptedSettings()
    {
        await using var fixture = Fixture.Create(0);
        fixture.State.FailPrivateMode = true;
        await using var settings = new TrialServerSettings(fixture.Connection);

        await Assert.ThrowsAsync<HubException>(() => settings.ApplyAsync(TestContext.Current.CancellationToken));
        Assert.True(settings.NeedsRestore);
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
        Assert.Contains("SetSwitchMoveTime:5000", fixture.State.Calls);
        Assert.Contains("SetServerMode:0", fixture.State.Calls);
    }

    /// <summary>一方の復元が失敗しても、残る設定の復元を実行する。</summary>
    [Fact]
    public async Task RestoreReportsEachFailureAndAttemptsBothSettings()
    {
        await using var fixture = Fixture.Create(0);
        await using var settings = new TrialServerSettings(fixture.Connection);
        await settings.ApplyAsync(TestContext.Current.CancellationToken);
        fixture.State.FailRestore = true;

        var failures = await settings.RestoreAsync();

        Assert.Equal(2, failures.Length);
        Assert.All(failures, failure => Assert.False(string.IsNullOrWhiteSpace(failure)));
        Assert.True(settings.NeedsRestore);
        Assert.Contains("SetSwitchMoveTime:5000", fixture.State.Calls);
        Assert.Contains("SetServerMode:0", fixture.State.Calls);
        fixture.State.FailRestore = false;
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
    }

    /// <summary>試験ごとの呼び出し履歴と失敗条件を保持する。</summary>
    public sealed class FixtureState
    {
        /// <summary>サーバーモード。</summary>
        public int Mode { get; init; }
        /// <summary>通信の呼び出し履歴。</summary>
        public ConcurrentQueue<string> Calls { get; } = new();
        /// <summary>非公開への変更を失敗させる。</summary>
        public bool FailPrivateMode { get; set; }
        /// <summary>両方の設定復元を失敗させる。</summary>
        public bool FailRestore { get; set; }
    }

    /// <summary>試験用の設定変更API。</summary>
    public sealed class FixtureHub(FixtureState state) : Hub
    {
        /// <summary>数値のサーバーモードを返す。</summary>
        public int GetServerMode()
        {
            state.Calls.Enqueue("GetServerMode");
            return state.Mode;
        }

        /// <summary>転換時間の設定を受け付ける。</summary>
        public void SetSwitchMoveTime(int value)
        {
            state.Calls.Enqueue($"SetSwitchMoveTime:{value}");
            if (value == 5000 && state.FailRestore) throw new HubException("Switch restore failed");
        }

        /// <summary>サーバーモードの設定を受け付ける。</summary>
        public void SetServerMode(int value)
        {
            state.Calls.Enqueue($"SetServerMode:{value}");
            if ((value == 1 && state.FailPrivateMode) || (value == 0 && state.FailRestore))
                throw new HubException("Mode change failed");
        }
    }

    /// <summary>外部サーバーへ接続せずにSignalR通信を提供する。</summary>
    private sealed class Fixture(TestServer server, HubConnection connection, FixtureState state) : IAsyncDisposable
    {
        /// <summary>設定操作に使用する接続。</summary>
        public HubConnection Connection { get; } = connection;
        /// <summary>試験ごとのサーバー状態。</summary>
        public FixtureState State { get; } = state;

        /// <summary>指定したモードで試験用サーバーと未接続のクライアントを用意する。</summary>
        public static Fixture Create(int mode)
        {
            var state = new FixtureState { Mode = mode };
            var server = new TestServer(new WebHostBuilder().ConfigureServices(services =>
            {
                services.AddSingleton(state);
                services.AddRouting();
                services.AddSignalR();
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapHub<FixtureHub>("/hub/settings"));
            }));
            var connection = new HubConnectionBuilder().WithUrl("http://localhost/hub/settings", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
            }).Build();
            return new Fixture(server, connection, state);
        }

        /// <summary>試験用接続とサーバーを終了する。</summary>
        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            server.Dispose();
        }
    }
}
