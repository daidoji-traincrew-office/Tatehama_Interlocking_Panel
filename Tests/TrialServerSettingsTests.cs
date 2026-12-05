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
    /// <summary>転換時間を試験用に変更し、終了時に復元する。</summary>
    [Fact]
    public async Task SwitchTimeIsRestored()
    {
        await using var fixture = Fixture.Create();
        await using var settings = new TrialServerSettings(fixture.Connection);

        Assert.False(await settings.ApplyAsync(TestContext.Current.CancellationToken));
        Assert.True(settings.NeedsRestore);
        Assert.Equal(new[] { "SetSwitchMoveTime:50" }, fixture.State.Calls.ToArray());
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
        Assert.Equal(new[] { "SetSwitchMoveTime:50", "SetSwitchMoveTime:5000" }, fixture.State.Calls.ToArray());
    }

    /// <summary>復元の失敗を通知し、次回の操作で再試行する。</summary>
    [Fact]
    public async Task RestoreFailureCanBeRetried()
    {
        await using var fixture = Fixture.Create();
        await using var settings = new TrialServerSettings(fixture.Connection);
        await settings.ApplyAsync(TestContext.Current.CancellationToken);
        fixture.State.FailRestore = true;

        var failures = await settings.RestoreAsync();

        Assert.Single(failures);
        Assert.All(failures, failure => Assert.False(string.IsNullOrWhiteSpace(failure)));
        Assert.True(settings.NeedsRestore);
        Assert.Contains("SetSwitchMoveTime:5000", fixture.State.Calls);
        fixture.State.FailRestore = false;
        Assert.Empty(await settings.RestoreAsync());
        Assert.False(settings.NeedsRestore);
    }

    /// <summary>試験ごとの呼び出し履歴と失敗条件を保持する。</summary>
    public sealed class FixtureState
    {
        /// <summary>通信の呼び出し履歴。</summary>
        public ConcurrentQueue<string> Calls { get; } = new();
        /// <summary>設定復元を失敗させる。</summary>
        public bool FailRestore { get; set; }
    }

    /// <summary>試験用の設定変更API。</summary>
    public sealed class FixtureHub(FixtureState state) : Hub
    {
        /// <summary>転換時間の設定を受け付ける。</summary>
        public void SetSwitchMoveTime(int value)
        {
            state.Calls.Enqueue($"SetSwitchMoveTime:{value}");
            if (value == 5000 && state.FailRestore) throw new HubException("Switch restore failed");
        }

    }

    /// <summary>外部サーバーへ接続せずにSignalR通信を提供する。</summary>
    private sealed class Fixture(TestServer server, HubConnection connection, FixtureState state) : IAsyncDisposable
    {
        /// <summary>設定操作に使用する接続。</summary>
        public HubConnection Connection { get; } = connection;
        /// <summary>試験ごとのサーバー状態。</summary>
        public FixtureState State { get; } = state;

        /// <summary>試験用サーバーと未接続のクライアントを用意する。</summary>
        public static Fixture Create()
        {
            var state = new FixtureState();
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
