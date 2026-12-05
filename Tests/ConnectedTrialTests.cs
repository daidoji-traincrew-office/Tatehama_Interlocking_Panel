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
using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public sealed class ConnectedTrialTests
{
    [Fact]
    public async Task ExistingTransportBlocksOnlyTrialEquipmentUntilReleased()
    {
        using var server = Server();
        await using var connection = Connection(server);
        await using var client = new ReceiveClient();
        await connection.StartAsync(TestContext.Current.CancellationToken);
        typeof(ReceiveClient).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, connection);
        client.State.BeginConnection();
        using (var trial = client.TryBeginTrial(new[] { "EXAMPLE" }, new[] { "DESTINATION" }))
        {
            Assert.NotNull(trial);
            Assert.Null(client.TryBeginTrial(new[] { "OTHER" }, Array.Empty<string>()));
            Assert.True(client.IsTrialRunning);
            Assert.True(client.IsTrialEquipment("PhysicalLevers", "EXAMPLE"));
            Assert.True(client.IsTrialEquipment("PhysicalButtons", "DESTINATION"));
            Assert.False(client.IsTrialEquipment("PhysicalButtons", "EXAMPLE"));
            Assert.False(await client.SendOperationAsync(PanelOperation.Lever("EXAMPLE", 2), TestContext.Current.CancellationToken));
            Assert.True(await trial.SendAsync(PanelOperation.Lever("EXAMPLE", 2), TestContext.Current.CancellationToken));
            Assert.Equal(2, client.State.Snapshot.Data.GetProperty("PhysicalLevers")[0].GetProperty("State").GetInt32());
            Assert.False(await client.SendOperationAsync(PanelOperation.Button("DESTINATION", true), TestContext.Current.CancellationToken));
            Assert.True(await client.SendOperationAsync(PanelOperation.Lever("OTHER", 2), TestContext.Current.CancellationToken));
            Assert.True(await client.SendOperationAsync(PanelOperation.Button("EXAMPLE", true), TestContext.Current.CancellationToken));
            Assert.False(await trial.SendAsync(PanelOperation.Lever("OTHER", 2), TestContext.Current.CancellationToken));
            Assert.True(await trial.SendAsync(PanelOperation.Button("DESTINATION", true), TestContext.Current.CancellationToken));
            Assert.True(await trial.SendAsync(PanelOperation.Button("DESTINATION", false), TestContext.Current.CancellationToken));
            Assert.True(await trial.SendAsync(PanelOperation.Lever("EXAMPLE", 1), TestContext.Current.CancellationToken));
            // A new connection generation invalidates an outstanding trial, even if transport stays connected in this test.
            client.State.BeginConnection();
            Assert.False(await trial.SendAsync(PanelOperation.Lever("EXAMPLE", 1), TestContext.Current.CancellationToken));
        }
        Assert.False(client.IsTrialRunning);
        Assert.False(client.IsTrialEquipment("PhysicalButtons", "DESTINATION"));
        Assert.True(await client.SendOperationAsync(PanelOperation.Lever("EXAMPLE", 1), TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task CancelledQueuedTrialOperationNeverReachesTransport()
    {
        using var server = Server();
        var gate = server.Services.GetRequiredService<Gate>(); gate.Hold = true;
        await using var connection = Connection(server);
        await using var client = new ReceiveClient();
        await connection.StartAsync(TestContext.Current.CancellationToken);
        typeof(ReceiveClient).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, connection);
        using var trial = client.TryBeginTrial(new[] { "FIRST", "QUEUED" }, Array.Empty<string>()); Assert.NotNull(trial);
        var first = trial.SendAsync(PanelOperation.Lever("FIRST", 2), TestContext.Current.CancellationToken);
        await gate.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource();
        var queued = trial.SendAsync(PanelOperation.Lever("QUEUED", 2), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        gate.Release.TrySetResult(); Assert.True(await first);
        Assert.Equal(new[] { "FIRST" }, gate.Names);
    }
    [Fact]
    public void ScheduledEvidenceExcludesEchoMissingFieldsAndPreviousConnection()
    {
        var state = new ReceiveState(); var simulation = new TrialSimulation();
        state.BeginConnection(); state.StartScheduledReceiveMonitoring();
        Assert.False(TrialFrameReader.Read(state, true, true).Fresh);
        state.AcceptData(simulation.Snapshot.Data); state.AcceptSignals(simulation.Snapshot.Signals);
        var before = TrialFrameReader.Read(state, true, true); Assert.True(before.Fresh);
        var op = PanelOperation.Lever("TH999_1", 2);
        state.AcceptOperationResponse(op, op.Payload);
        var echoed = TrialFrameReader.Read(state, true, true);
        Assert.Equal(before.Sequence, echoed.Sequence); Assert.Equal("1", echoed.Get("PhysicalLevers", "TH999_1", "State"));
        state.AcceptData(JsonSerializer.SerializeToElement(new { Points = Array.Empty<object>() }));
        Assert.Null(TrialFrameReader.Read(state, true, true).Get("PhysicalLevers", "TH999_1", "State"));
        state.BeginConnection();
        var reconnected = TrialFrameReader.Read(state, true, true);
        Assert.NotEqual(before.Epoch, reconnected.Epoch); Assert.False(reconnected.Fresh); Assert.Empty(reconnected.Values);
        state.AcceptData(simulation.Snapshot.Data, before.Epoch); state.AcceptSignals(simulation.Snapshot.Signals, before.Epoch);
        Assert.Empty(TrialFrameReader.Read(state, true, true).Values);
        state.AcceptData(simulation.Snapshot.Data); Assert.False(TrialFrameReader.Read(state, true, true).Fresh);
    }
    [Fact]
    public void AmbiguousReceivedEquipmentCannotBeUsedAsEvidence()
    {
        var state = new ReceiveState();
        state.StartScheduledReceiveMonitoring();
        state.AcceptData(JsonSerializer.SerializeToElement(new { Routes = new[] { new { RouteName = "X", IsRouteSecured = 0 }, new { RouteName = "X", IsRouteSecured = 1 } } }));
        state.AcceptSignals(JsonSerializer.SerializeToElement(Array.Empty<object>()));
        var frame = TrialFrameReader.Read(state, true, true);
        Assert.False(frame.Fresh);
        Assert.Null(frame.Get("Routes", "X", "IsRouteSecured"));
    }
    private static TestServer Server() => new(new WebHostBuilder().ConfigureServices(s =>
    { s.AddRouting(); s.AddSignalR(); s.AddSingleton<Gate>(); }).Configure(app =>
    { app.UseRouting(); app.UseEndpoints(e => e.MapHub<TrialHub>("/hub/interlocking")); }));
    private static HubConnection Connection(TestServer server) => new HubConnectionBuilder().WithUrl("http://localhost/hub/interlocking", o =>
    { o.Transports = HttpTransportType.LongPolling; o.HttpMessageHandlerFactory = _ => server.CreateHandler(); }).Build();
    public sealed class Gate
    {
        public bool Hold;
        public List<string> Names { get; } = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public sealed class TrialHub(Gate gate) : Hub
    {
        /// <summary>着点操作を実通信と同じ契約で応答する。</summary>
        public JsonElement SetDestinationButtonState(JsonElement operation) => operation;
        public async Task<JsonElement> SetPhysicalLeverData(JsonElement operation)
        {
            gate.Names.Add(operation.GetProperty("Name").GetString()!);
            if (gate.Hold) { gate.Entered.TrySetResult(); await gate.Release.Task; }
            return operation;
        }
    }
}
