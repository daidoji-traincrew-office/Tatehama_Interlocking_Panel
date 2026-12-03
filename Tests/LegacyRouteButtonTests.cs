using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;
using Xunit;

public class LegacyRouteButtonTests
{
    public static ReceiveSnapshot Snapshot(int a = 1, int b = 1, bool secured = false, bool? unknown = false, bool secondOrigin = false)
    {
        var store = new ReceiveState();
        store.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = new[] { new { Name = "TH99_11", State = a }, new { Name = "TH99_22", State = b }, new { Name = "TH99_33", State = secondOrigin ? 2 : 1 } },
            PhysicalButtons = new[] { "1P", "2P", "3P", "4P" }.Select(n => new { Name = "TH99_" + n, IsRaised = 0 }),
            Routes = new[] {
                new { RouteName = "R1", LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = unknown == null ? (int?)null : secured ? 1 : 0 },
                new { RouteName = "R2", LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_2P", IsRouteSecured = (int?)0 },
                new { RouteName = "R3", LeverName = "TH99_22", LeverState = 0, DestinationButtonName = "TH99_3P", IsRouteSecured = (int?)0 },
                new { RouteName = "R4", LeverName = "TH99_33", LeverState = 2, DestinationButtonName = "TH99_4P", IsRouteSecured = (int?)0 },
                new { RouteName = "R5", LeverName = "TH99_33", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = (int?)0 }
            }
        }));
        return store.Snapshot;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginRequiresExplicitCancellationBeforeAndAfterPair(bool secured)
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secured: secured), "TH99_11R", false, out var state));
        Assert.True(state!.SourceLit);
        Assert.Null(state.Press);
        Assert.Equal("SetPhysicalLeverData", state.Cancel!.Method);
        Assert.Equal("TH99_11", state.Cancel.Name);
        Assert.Equal(1, state.Cancel.Payload.GetProperty("State").GetInt32());
        Assert.Null(state.Release);
    }

    [Fact]
    public void UnselectedOriginHasNoCancellationAndOppositeDirectionIsNotCancelled()
    {
        foreach (int position in new[] { 0, 1 })
        {
            Assert.True(LegacyRouteButton.TryRead(Snapshot(a: position), "TH99_11R", false, out var state));
            Assert.Null(state!.Cancel);
        }
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2), "TH99_22L_1P", true, out var split));
        Assert.Equal("TH99_1P", split!.Press!.Name);
        Assert.Null(split.Cancel);
    }

    [Theory]
    [InlineData("TH99_11R", false, "TH99")]
    [InlineData("TH99_22L_1P", true, "TH99")]
    [InlineData("TH99_1P", false, null)]
    [InlineData("TH99_CANCEL", false, null)]
    [InlineData("TH99_22L_1P", false, null)]
    public void CancellationTargetUsesTheButtonsOwnOrigin(string name, bool split, string? station)
        => Assert.Equal(station, LegacyRouteButton.GetOriginStation(name, split));

    [Fact]
    public void SplitChoosesDestinationOnlyForAnUnconfirmedActiveOrigin()
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(), "TH99_22L_1P", true, out var source));
        Assert.Equal("TH99_22", source!.Press!.Name);
        Assert.Equal(0, source.Press.Payload.GetProperty("State").GetInt32());
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2), "TH99_22L_1P", true, out var destination));
        Assert.Equal("TH99_1P", destination!.Press!.Name);
        Assert.Equal(1, destination.Press.Payload.GetProperty("IsRaised").GetInt32());
        Assert.Equal(0, destination.Release!.Payload.GetProperty("IsRaised").GetInt32());
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secured: true), "TH99_33R_2P", true, out var other));
        Assert.Equal("SetPhysicalLeverData", other!.Press!.Method);
        Assert.Equal("TH99_33", other.Press.Name);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LitDestinationCannotBecomeOriginEvenAfterSourceReturns(int origin)
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: origin, secured: true), "TH99_22L_1P", true, out var state));
        Assert.True(state!.DestinationLit);
        Assert.False(state.SourceLit);
        Assert.Null(state.Press);
        Assert.Null(state.Release);
    }

    [Fact]
    public void ActiveSourceListsOnlyItsOwnDestinations()
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secured: true), "TH99_11R", false, out var state));
        Assert.Equal(new[] { "TH99_1P", "TH99_2P" }, state!.ActiveDestinations);
        Assert.True(LegacyRouteButton.TryRead(Snapshot(), "TH99_11R", false, out state));
        Assert.Empty(state!.ActiveDestinations);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void SplitLampsAreIndependent(bool source, bool destination)
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, b: source ? 0 : 1, secured: destination), "TH99_22L_1P", true, out var state));
        Assert.Equal(source, state!.SourceLit);
        Assert.Equal(destination, state.DestinationLit);
    }

    [Fact]
    public void DestinationOnlyUsesSecuredStateAndCannotSelectAnAmbiguousOrigin()
    {
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secured: true), "TH99_1P", false, out var confirmed));
        Assert.True(confirmed!.DestinationLit);
        Assert.Null(confirmed.Press);
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secondOrigin: true), "TH99_22L_1P", true, out var ambiguous));
        Assert.Null(ambiguous!.Press);
        Assert.Null(ambiguous.Release);
    }

    [Fact]
    public void RouteScopeRequiresSquareButtonsAtBothEnds()
    {
        var panel = new[] { ("TH99_22L_1P", true), ("TH99_3P", false) };
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2, secured: true), "TH99_22L_1P", true, out var state, panel));
        Assert.False(state!.DestinationLit);
        Assert.Equal("TH99_22", state.Press!.Name);
        Assert.True(LegacyRouteButton.TryRead(Snapshot(a: 2), "TH99_11R", false, out state,
            new[] { ("TH99_11R", false), ("TH99_22L_1P", true) }));
        Assert.Equal(new[] { "TH99_1P" }, state!.ActiveDestinations);
    }

    [Fact]
    public void MissingStateAndWrongStructureCannotOperate()
    {
        Assert.False(LegacyRouteButton.TryRead(Snapshot(a: 2, unknown: null), "TH99_22L_1P", true, out _));
        Assert.False(LegacyRouteButton.TryRead(Snapshot(), "TH99_22L_1P", false, out _));
        Assert.False(LegacyRouteButton.TryRead(Snapshot(), "TH99_22L", true, out _));
        Assert.False(LegacyRouteButton.TryRead(new ReceiveState().Snapshot, "TH99_22L_1P", true, out _));
        Assert.False(LegacyRouteButton.TryRead(Snapshot(), "TH98_22L_1P", true, out _));
    }
}
