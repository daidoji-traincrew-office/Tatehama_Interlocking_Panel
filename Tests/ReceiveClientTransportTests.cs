using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tatehama_Interlocking_Panel.Communication;
using Xunit;

public class ReceiveClientTransportTests
{
    [Fact]
    public async Task ActualSendEntryPointTransportsAndMergesPressAndRelease()
    {
        using var server = new TestServer(new WebHostBuilder().ConfigureServices(services =>
        {
            services.AddRouting();
            services.AddSignalR();
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapHub<FixtureHub>("/hub/interlocking"));
        }));
        await using var connection = new HubConnectionBuilder().WithUrl("http://localhost/hub/interlocking", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => server.CreateHandler();
        }).Build();
        await using var client = new ReceiveClient();
        Assert.False(await client.SendOperationAsync(PanelOperation.IlluminatedButton("split", true)));
        await connection.StartAsync(TestContext.Current.CancellationToken);
        // Supply the transport after test authentication, without touching real credentials or production endpoints.
        typeof(ReceiveClient).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, connection);
        connection.On<JsonElement>("ReceiveData", client.State.AcceptData);
        foreach (var pressed in new[] { true, false })
        {
            Assert.True(await client.SendOperationAsync(PanelOperation.IlluminatedButton("split", pressed)));
            Assert.True(IlluminatedButtonState.TryRead(client.State.Snapshot, "split", out var state));
            Assert.Equal(pressed, state!.IsPressed);
            Assert.True(state.UpperIsLit);
            Assert.False(state.LowerIsLit);
        }
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.State.Changed += snapshot =>
        {
            if (IlluminatedButtonState.TryRead(snapshot, "single", out _)) received.TrySetResult();
        };
        await connection.InvokeAsync("SendFixtureSnapshot", TestContext.Current.CancellationToken);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(IlluminatedButtonState.TryRead(client.State.Snapshot, "single", out var single));
        Assert.True(single!.IsLit);
        Assert.False(single.IsPressed);
        Assert.True(await client.SendOperationAsync(PanelOperation.IlluminatedButton("split", false)));
        Assert.True(await client.SendOperationAsync(PanelOperation.Button("legacy", true)));
        Assert.Equal(1, client.State.Snapshot.Data.GetProperty("PhysicalButtons")[0].GetProperty("IsRaised").GetInt32());
        // 仮ボタンも既存の送信入口を通す。操作DTOには進路状態を追加しない。
        client.State.AcceptData(LegacyRouteButtonTests.Snapshot().Data);
        Assert.True(LegacyRouteButton.TryRead(client.State.Snapshot, "TH99_11R", false, out var origin));
        Assert.True(await client.SendOperationAsync(origin!.Press!));
        Assert.True(LegacyRouteButton.TryRead(client.State.Snapshot, "TH99_22L_1P", true, out var destination));
        Assert.Equal("SetDestinationButtonState", destination!.Press!.Method);
        Assert.True(await client.SendOperationAsync(destination.Press));
        Assert.Equal(1, client.State.Snapshot.Data.GetProperty("PhysicalButtons").EnumerateArray().Single(b => b.GetProperty("Name").GetString() == "TH99_1P").GetProperty("IsRaised").GetInt32());
        Assert.True(await client.SendOperationAsync(destination.Release!));
        Assert.Equal(0, client.State.Snapshot.Data.GetProperty("PhysicalButtons").EnumerateArray().Single(b => b.GetProperty("Name").GetString() == "TH99_1P").GetProperty("IsRaised").GetInt32());
        Assert.True(LegacyRouteButton.TryRead(client.State.Snapshot, "TH99_11R", false, out var cancel));
        Assert.Null(cancel!.Press);
        Assert.Equal(1, cancel.Cancel!.Payload.GetProperty("State").GetInt32());
        Assert.True(await client.SendOperationAsync(cancel.Cancel));
        await connection.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(await client.SendOperationAsync(PanelOperation.IlluminatedButton("split", true)));
        Assert.True(IlluminatedButtonState.TryRead(client.State.Snapshot, "split", out var retained));
        Assert.False(retained!.IsPressed);
    }

    public sealed class FixtureHub : Hub
    {
        public object SetIlluminatedButtonState(JsonElement operation)
        {
            Assert.Equal(2, operation.EnumerateObject().Count());
            return new { Name = operation.GetProperty("Name").GetString(), Kind = 1,
                IsPressed = operation.GetProperty("IsPressed").GetBoolean(), UpperIsLit = true, LowerIsLit = false };
        }

        public Task SendFixtureSnapshot() => Clients.Caller.SendAsync("ReceiveData", new
        {
            IlluminatedButtons = new[] { new { Name = "single", Kind = 0, IsPressed = false, IsLit = true } }
        });

        public JsonElement SetPhysicalLeverData(JsonElement operation)
        {
            Assert.Equal(2, operation.EnumerateObject().Count());
            return operation;
        }

        public JsonElement SetDestinationButtonState(JsonElement operation)
        {
            Assert.Equal(3, operation.EnumerateObject().Count());
            return operation;
        }
    }
}
