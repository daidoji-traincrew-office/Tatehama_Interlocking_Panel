using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public class PointTrialTests
{
    private static readonly TrialRoute A = SyntheticTrialSource.Route(1);
    private static readonly TrialRoute B = SyntheticTrialSource.Route(2, true);
    private static readonly TrialRoute C = SyntheticTrialSource.Route(3);
    private static TrialRow Row(int row, params TrialRoute[] routes) => new(row, "TH999", "1", routes, Array.Empty<string>());
    private static Task<TrialVisualDecision> Ok(TrialRow _, CancellationToken token) => Task.FromResult(new TrialVisualDecision(true, ""));

    [Fact]
    public async Task DisconnectedPanelCannotSendEvenWithValidInput()
    {
        var panel = new FakePanel(A) { CanOperate = false };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new TrialRunner(panel).RunAsync(new Source(Row(1, A)), "TH999", Ok, CancellationToken.None));
        Assert.Empty(panel.Calls);
    }
    [Fact]
    public async Task RowOrderDuplicatesEarlyNotificationsAndRecoveryArePreserved()
    {
        var p = new FakePanel(A, B);
        var result = await Run(p, new FakeClock(), Row(10, B, A), Row(11, A));
        Assert.All(result, r => Assert.Equal("OK", r.Outcome));
        Assert.Equal(new[] { A.Name, A.Name, B.Name }, result.Select(r => r.Route));
        Assert.Equal(new[] { 10, 11, 10 }, result.Select(r => r.SourceRow));
        Assert.Equal(new[] { "set:" + B.Name, "press:" + B.Destination, "release:" + B.Destination,
            "set:" + A.Name, "press:" + A.Destination, "release:" + A.Destination,
            "restore:" + A.Name, "cancel:" + B.CancelLayer, "restore:" + B.Name,
            "set:" + A.Name, "press:" + A.Destination, "release:" + A.Destination, "restore:" + A.Name }, p.Calls);
    }
    [Fact]
    public async Task ThreeRoutesUseOneDeadlineAfterLastOperation()
    {
        var clock = new FakeClock();
        var p = new FakePanel(A, B, C) { ChangeOnPress = false };
        p.OnSet = _ => clock.Advance(TimeSpan.FromSeconds(2));
        var result = await Run(p, clock, Row(1, A, B, C));
        Assert.All(result, r => Assert.Contains("15秒タイムアウト", r.Reason));
        Assert.InRange(clock.Now.TotalSeconds, 21, 21.1);
        Assert.Equal(3, p.Calls.Count(c => c.StartsWith("restore:")));
    }
    [Fact]
    public async Task SecuredOnlyReleasesButtonAndDoesNotPass()
    {
        var p = new FakePanel(A) { ChangeOnPress = false };
        var result = await Run(p, new FakeClock(), Row(1, A));
        Assert.Contains("release:" + A.Destination, p.Calls);
        Assert.Contains("15秒タイムアウト", result[0].Reason);
    }
    [Fact]
    public async Task AutomaticButtonDropDoesNotSendDuplicateRelease()
    {
        var p = new FakePanel(A) { AutoDrop = true };
        var result = await Run(p, new FakeClock(), Row(1, A));
        Assert.Equal("OK", result[0].Outcome);
        Assert.DoesNotContain("release:" + A.Destination, p.Calls);
    }
    [Fact]
    public async Task ChangesBeforeLastResponseAreRetained()
    {
        var p = new FakePanel(A, B);
        var clock = new FakeClock();
        var result = await Run(p, clock, Row(1, A, B));
        Assert.All(result, r => Assert.Equal("OK", r.Outcome));
        Assert.Equal(TimeSpan.Zero, clock.Now);
    }
    [Fact]
    public async Task IndependentEvidenceForLaterRouteBeforeItsOperationIsRetained()
    {
        var panel = new FakePanel(A, B) { ChangeOnPress = false };
        panel.OnSet = route => { if (route.Name == A.Name) { panel.Change(A); panel.Change(B); } };
        var clock = new FakeClock();
        var results = await Run(panel, clock, Row(1, A, B));
        Assert.All(results, result => Assert.Equal("OK", result.Outcome));
        Assert.Equal(TimeSpan.Zero, clock.Now);
        Assert.Equal(new[] { "set:" + A.Name, "set:" + B.Name }, panel.Calls.Where(c => c.StartsWith("set:")));
    }
    [Fact]
    public async Task UnrelatedChangeDoesNotCompleteTarget()
    {
        var p = new FakePanel(A, B) { ChangeOnPress = false };
        var clock = new FakeClock { OnDelay = () => p.Change(B) };
        var result = await Run(p, clock, Row(1, A));
        Assert.Contains("15秒タイムアウト", result[0].Reason);
    }
    [Fact]
    public async Task AllRoutesNeedEvidenceAndCurrentTargetState()
    {
        var p = new FakePanel(A, B);
        p.OnSet = r => { if (r.Name == B.Name) p.Set(A.Evidence[0].Field, "false"); };
        var result = await Run(p, new FakeClock(), Row(1, A, B));
        Assert.Contains("15秒タイムアウト", result.Single(r => r.Route == A.Name).Reason);
        Assert.Equal("OK", result.Single(r => r.Route == B.Name).Outcome);
    }
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task BothSvgCategoriesAreRequired(bool lights, bool tracks)
    {
        var p = new FakePanel(A) { RenderLights = lights, RenderTracks = tracks };
        int judged = 0;
        var result = await new TrialRunner(p, new FakeClock()).RunAsync(new Source(Row(1, A)), "TH999", (_, _) => { judged++; return Task.FromResult(new TrialVisualDecision(true, "")); }, CancellationToken.None);
        Assert.Contains("SVG差分異常", result[0].Reason);
        Assert.Equal(0, judged);
        Assert.Contains("restore:" + A.Name, p.Calls);
    }
    [Fact]
    public async Task VisualNgIsRetainedAndNextRowFollowsRecovery()
    {
        var p = new FakePanel(A);
        var result = await new TrialRunner(p, new FakeClock()).RunAsync(new Source(Row(1, A), Row(2, A)), "TH999",
            (r, _) => Task.FromResult(new TrialVisualDecision(r.SourceRow == 2, "灯が読めない")), CancellationToken.None);
        Assert.Equal("NG", result[0].Outcome); Assert.Contains("灯が読めない", result[0].Reason);
        Assert.Equal("OK", result[1].Outcome);
    }
    [Fact]
    public async Task FailedRecoveryStopsNextRow()
    {
        var p = new FakePanel(A) { FailRecovery = true };
        var result = await Run(p, new FakeClock(), Row(1, A), Row(2, A));
        Assert.Contains("復旧未確認", result[0].Reason); Assert.Equal("未実行", result[1].Outcome);
        Assert.Single(p.Calls, c => c.StartsWith("set:"));
    }
    [Fact]
    public async Task PartialFailureRestoresBeforeContinuingIndependentRemainingRoute()
    {
        var p = new FakePanel(A, B, C) { FailRoute = B.Name };
        var result = await Run(p, new FakeClock(), Row(1, A, B, C));
        Assert.Equal("NG", result[0].Outcome); Assert.Equal("NG", result[1].Outcome); Assert.Equal("OK", result[2].Outcome);
        Assert.True(p.Calls.IndexOf("restore:" + B.Name) < p.Calls.IndexOf("set:" + C.Name));
        Assert.Contains("restore:" + A.Name, p.Calls); Assert.Contains("restore:" + B.Name, p.Calls);
    }
    [Theory]
    [InlineData("cable")]
    [InlineData("fresh")]
    [InlineData("connected")]
    public async Task StartRequiresCableClearAndActualCurrentData(string missing)
    {
        var p = new FakePanel(A);
        p.Frame = p.Frame with { CableClear = missing != "cable", Fresh = missing != "fresh", Connected = missing != "connected" };
        var result = await Run(p, new FakeClock(), Row(1, A));
        Assert.Equal("NG", result[0].Outcome); Assert.Empty(p.Calls);
    }
    [Fact]
    public async Task ReconnectCannotReuseOldObservationOrSendRecoveryToNewSession()
    {
        var p = new FakePanel(A) { ChangeOnPress = false };
        var clock = new FakeClock { OnDelay = () => { p.Frame = p.Frame with { Epoch = 2 }; p.Change(A); } };
        var result = await Run(p, clock, Row(1, A), Row(2, A));
        Assert.Contains("再接続", result[0].Reason); Assert.Contains("復旧未確認", result[0].Reason);
        Assert.Equal("未実行", result[1].Outcome); Assert.DoesNotContain("restore:" + A.Name, p.Calls);
    }
    [Fact]
    public async Task CancellationDuringVisualWaitRestoresOwnedEquipment()
    {
        using var cts = new CancellationTokenSource();
        var p = new FakePanel(A);
        var result = await new TrialRunner(p, new FakeClock()).RunAsync(new Source(Row(1, A), Row(2, A)), "TH999", (_, token) =>
        {
            cts.Cancel(); return Task.FromCanceled<TrialVisualDecision>(token);
        }, cts.Token);
        Assert.Equal("中止", result[0].Outcome); Assert.Equal("未実行", result[1].Outcome);
        Assert.Contains("restore:" + A.Name, p.Calls);
    }
    [Fact]
    public async Task MissingMappingOrSharedEvidenceCannotPass()
    {
        var p = new FakePanel(A, B);
        var result = await Run(p, new FakeClock(), Row(1, A with { MappingEvidence = "" }), Row(2, A, B with { Evidence = A.Evidence }));
        Assert.All(result, r => Assert.Contains("対応根拠", r.Reason)); Assert.Empty(p.Calls);
    }
    [Fact]
    public async Task AlreadySecuredIsNotNewSuccess()
    {
        var p = new FakePanel(A); p.Set(new("Routes", A.Name, "IsRouteSecured"), "1");
        var result = await Run(p, new FakeClock(), Row(1, A));
        Assert.Contains("初期条件", result[0].Reason); Assert.Empty(p.Calls);
    }
    [Fact]
    public void ThreeSecondStationaryHoldRestartsAfterPanAndFiresOnce()
    {
        var hold = new StationaryMiddleHold();
        hold.Begin(1, 2, TimeSpan.Zero);
        Assert.False(hold.Poll(TimeSpan.FromMilliseconds(2999)));
        hold.Move(2, 2, TimeSpan.FromSeconds(2));
        Assert.False(hold.Poll(TimeSpan.FromSeconds(3)));
        Assert.True(hold.Poll(TimeSpan.FromSeconds(5)));
        Assert.False(hold.Poll(TimeSpan.FromSeconds(8)));
        hold.End(); Assert.False(hold.Poll(TimeSpan.FromSeconds(10)));
        hold.Begin(2, 2, TimeSpan.FromSeconds(10)); hold.End(); Assert.False(hold.Poll(TimeSpan.FromSeconds(13)));
    }
    [Fact]
    public async Task SimulationPublishesBeforeReplyWithoutAnyTransport()
    {
        var simulation = new TrialSimulation();
        var events = new List<TrialFrame>(); simulation.Received += events.Add;
        Assert.True(await simulation.SendAsync(Tatehama_Interlocking_Panel.Communication.PanelOperation.Lever(A.Lever, 2), CancellationToken.None));
        Assert.True(await simulation.SendAsync(Tatehama_Interlocking_Panel.Communication.PanelOperation.Button(A.Destination!, true), CancellationToken.None));
        Assert.Equal("1", events.Last().Get("Routes", A.Name, "IsRouteSecured"));
        Assert.Equal("true", events.Last().Get(A.Evidence[0].Field));
    }

    [Fact]
    public async Task ChangeAtOrAfterDeadlineCannotBecomeSuccess()
    {
        var p = new FakePanel(A) { ChangeOnPress = false };
        var clock = new FakeClock();
        clock.OnDelay = () => { if (clock.Now >= TimeSpan.FromSeconds(15)) p.Change(A); };
        var result = await Run(p, clock, Row(1, A));
        Assert.Contains("15秒タイムアウト", result[0].Reason);
    }
    [Fact]
    public async Task EvidenceLostDuringVisualJudgmentCannotBecomeOk()
    {
        var p = new FakePanel(A);
        var result = await new TrialRunner(p, new FakeClock()).RunAsync(new Source(Row(1, A)), "TH999", (_, _) =>
        {
            p.Set(A.Evidence[0].Field, A.Evidence[0].Before);
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, CancellationToken.None);
        Assert.Equal("NG", result[0].Outcome);
        Assert.Contains("期待状態", result[0].Reason);
        Assert.Contains("restore:" + A.Name, p.Calls);
    }
    [Fact]
    public async Task MissingSvgPartCannotReachVisualJudgment()
    {
        var p = new FakePanel(A) { MissingVisual = true };
        var result = await Run(p, new FakeClock(), Row(1, A));
        Assert.Contains("対象SVG部品", result[0].Reason); Assert.Empty(p.Calls);
    }
    [Fact]
    public async Task ControlledPointMissingIsEquipmentFailure()
    {
        var p = new FakePanel(A);
        var result = await Run(p, new FakeClock(), Row(1, A) with { ControlledPoints = new[] { "TH999_W1" } });
        Assert.Contains("制御転てつ器", result[0].Reason); Assert.Empty(p.Calls);
    }
    [Fact]
    public async Task StationFilterDoesNotSortByNumberOrRemoveDuplicateRows()
    {
        var p = new FakePanel(A);
        var result = await Run(p, new FakeClock(), Row(1, A) with { Station = "OTHER" }, Row(2, A), Row(3, A));
        Assert.Equal(new[] { 2, 3 }, result.Select(r => r.SourceRow));
        Assert.Equal(2, p.Calls.Count(c => c.StartsWith("set:")));
    }
    [Fact]
    public async Task CableFailureDuringWaitStopsAndDoesNotContinue()
    {
        var p = new FakePanel(A) { ChangeOnPress = false };
        var clock = new FakeClock { OnDelay = () => p.Frame = p.Frame with { CableClear = false } };
        var result = await Run(p, clock, Row(1, A), Row(2, A));
        Assert.Contains("断芯", result[0].Reason); Assert.Equal("未実行", result[1].Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CenterCanChangeBothDrawingsButOnlyExpectedReverseCompletes(bool reachesReverse)
    {
        var point = new TrialField("Points", "TH999_W1", "State");
        var route = A with { Evidence = new[] { new TrialTransition(point, "0", "1") } };
        var p = new FakePanel(route) { ChangeOnPress = false, RenderIntermediate = true };
        var clock = new FakeClock();
        bool centerChangesBoth = false;
        clock.OnDelay = () =>
        {
            var value = reachesReverse && clock.Now >= TimeSpan.FromSeconds(2) ? "1" : "2";
            p.Set(point, value);
            if (value == "2")
            {
                var render = p.CaptureAsync(route.Lights.Concat(route.Tracks), CancellationToken.None).Result;
                centerChangesBoth |= render.Values.All(v => v == "rendered-lit");
            }
        };
        int judgments = 0;
        var result = await new TrialRunner(p, clock).RunAsync(new Source(Row(1, route)), "TH999", (_, _) =>
        { judgments++; return Task.FromResult(new TrialVisualDecision(true, "")); }, CancellationToken.None);
        Assert.True(centerChangesBoth);
        Assert.Equal(reachesReverse ? "OK" : "NG", result[0].Outcome);
        Assert.Equal(reachesReverse ? 1 : 0, judgments);
        if (!reachesReverse) Assert.Contains("15秒タイムアウト", result[0].Reason);
    }

    [Fact]
    public async Task NeutralLeverDoesNotRequireSwitchToReturnToPreviousDirection()
    {
        var route = A with { Evidence = new[] { new TrialTransition(new("Points", "TH999_W1", "State"), "0", "1") } };
        var p = new FakePanel(route) { KeepPointOnRestore = true };
        var result = await Run(p, new FakeClock(), Row(1, route));
        Assert.Equal("OK", result[0].Outcome);
        Assert.Equal("1", p.Current.Get(route.Evidence[0].Field));
        Assert.Equal("1", p.Current.Get("PhysicalLevers", route.Lever, "State"));
    }

    [Fact]
    public async Task InitialZeroBeforeScheduledPressIsNotMistakenForAutomaticDrop()
    {
        var p = new FakePanel(A) { DelayPressNotification = true };
        var clock = new FakeClock { OnDelay = p.Flush };
        var result = await Run(p, clock, Row(1, A));
        Assert.Equal("OK", result[0].Outcome);
        Assert.Contains("release:" + A.Destination, p.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockedTrackAndChangedSvgStillRequireStableRequestedPoint(bool reachesReverse)
    {
        var point = new TrialField("Points", "TH999_W21", "State");
        var route = A with { RequiredStates = new Dictionary<TrialField, string> { [point] = "1" }, SourcePosition = 2 };
        var panel = new FakePanel(route); panel.Set(point, "0");
        panel.OnSet = _ => panel.Set(point, "2");
        var clock = new FakeClock();
        clock.OnDelay = () => { if (reachesReverse && clock.Now >= TimeSpan.FromSeconds(2)) panel.Set(point, "1"); };
        int judgments = 0;
        var results = await new TrialRunner(panel, clock).RunAsync(new Source(Row(1, route)), "TH999", (_, _) =>
        { judgments++; return Task.FromResult(new TrialVisualDecision(true, "")); }, CancellationToken.None);
        Assert.Equal(reachesReverse ? "OK" : "NG", results[0].Outcome);
        Assert.Equal(reachesReverse ? 1 : 0, judgments); Assert.Equal(2, results[0].Position);
        if (!reachesReverse) Assert.Contains("15秒タイムアウト", results[0].Reason);
    }
    [Fact]
    public async Task NoTargetRowIsReportedWithoutOperations()
    {
        var panel = new FakePanel(A);
        var results = await Run(panel, new FakeClock(), Row(5));
        Assert.Equal("対象なし", Assert.Single(results).Outcome); Assert.Empty(panel.Calls);
    }

    [Fact]
    public async Task PreflightFailureIsRecordedAndDoesNotOperateOrSuppressFollowingRow()
    {
        var panel = new FakePanel(A, B);
        var results = await Run(panel, new FakeClock(), Row(1, A) with { PreflightError = "手順不足：枠1" }, Row(2, B));
        Assert.Equal("未実行", results.Single(r => r.SourceRow == 1).Outcome);
        Assert.Equal("OK", results.Single(r => r.SourceRow == 2).Outcome);
        Assert.DoesNotContain("set:" + A.Name, panel.Calls);
    }
    [Fact]
    public async Task EveryRouteNeedsItsOwnSvgDifference()
    {
        var panel = new FakePanel(A, B) { UnchangedRoute = B.Name };
        var results = await Run(panel, new FakeClock(), Row(1, A, B));
        Assert.Equal("OK", results.Single(r => r.Route == A.Name).Outcome);
        Assert.Contains("SVG差分異常", results.Single(r => r.Route == B.Name).Reason);
    }
    [Fact]
    public async Task SharedLockAloneCannotProveSecondSignalRoute()
    {
        var signalA = A with { Evidence = new[] { new TrialTransition(new("Signals", "S1", "Phase"), "1", TrialTransition.Proceed) } };
        var signalB = B with { Evidence = new[] { new TrialTransition(new("Signals", "S2", "Phase"), "1", TrialTransition.Proceed) } };
        var panel = new FakePanel(signalA, signalB) { ChangeOnPress = false };
        panel.OnSet = _ => { panel.Set(new("TrackCircuits", "SHARED", "Lock"), "true"); panel.Set(signalA.Evidence[0].Field, "3"); };
        var results = await Run(panel, new FakeClock(), Row(1, signalA, signalB));
        Assert.Equal("OK", results.Single(r => r.Route == A.Name).Outcome);
        Assert.Contains("15秒タイムアウト", results.Single(r => r.Route == B.Name).Reason);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignalEvidenceStillNeedsRequestedPointAfterCenter(bool reachesTarget)
    {
        var point = new TrialField("Points", "TH999_W21", "State");
        var signal = A with { Evidence = new[] { new TrialTransition(new("Signals", "S1", "Phase"), "1", TrialTransition.Proceed) },
            RequiredStates = new Dictionary<TrialField,string> { [point] = "1" } };
        var panel = new FakePanel(signal); panel.Set(point, "0");
        panel.OnSet = _ => panel.Set(point, "2");
        var clock = new FakeClock(); clock.OnDelay = () => { if (reachesTarget && clock.Now.TotalSeconds >= 2) panel.Set(point, "1"); };
        var results = await Run(panel, clock, Row(1, signal));
        Assert.Equal(reachesTarget ? "OK" : "NG", results[0].Outcome);
        if (!reachesTarget) Assert.Contains("15秒タイムアウト", results[0].Reason);
    }
    [Fact]
    public async Task SignalAndLockRestorationMustBeConfirmedBeforeFollowingRow()
    {
        var track = new TrialField("TrackCircuits", "SHARED", "Lock");
        var signal = A with { Evidence = new[] { new TrialTransition(new("Signals", "S1", "Phase"), "1", TrialTransition.Proceed) },
            RestoreStates = new Dictionary<TrialField,string> { [track] = "false" } };
        var panel = new FakePanel(signal, B); panel.Set(track, "false");
        panel.OnSet = _ => panel.Set(track, "true");
        var results = await Run(panel, new FakeClock(), Row(1, signal), Row(2, B));
        Assert.Contains("復旧未確認", results.Single(r=>r.SourceRow==1).Reason);
        Assert.Equal("未実行", results.Single(r=>r.SourceRow==2).Outcome);
        Assert.DoesNotContain("set:"+B.Name,panel.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CentralGroupSendsOneOperationAndJudgesEachTarget(bool secondClears)
    {
        var child = B with { OperationRoute = A.Name, Lever = A.Lever, Direction = A.Direction,
            Destination = A.Destination, OriginLayer = A.OriginLayer, CancelLayer = A.CancelLayer };
        var p = new FakePanel(A, child) { ChangeOnPress = false };
        p.OnSet = _ => { p.Change(A); if (secondClears) p.Change(child); };
        var result = await Run(p, new FakeClock(), Row(1, A, child));
        Assert.Equal("OK", result.Single(r => r.Route == A.Name).Outcome);
        Assert.Equal(secondClears ? "OK" : "NG", result.Single(r => r.Route == child.Name).Outcome);
        Assert.Single(p.Calls, c => c.StartsWith("set:"));
        Assert.Single(p.Calls, c => c.StartsWith("press:"));
        Assert.Single(p.Calls, c => c.StartsWith("restore:"));
        Assert.DoesNotContain("set:" + child.Name, p.Calls);
    }
    [Fact]
    public async Task SkippedSiblingIsRecordedAndIndependentRouteStillRuns()
    {
        var p = new FakePanel(A);
        var result = await Run(p, new FakeClock(), Row(1, A) with { Skipped = new[] { new TrialSkip(B.Name, 2, "正式受信と表示の対応なし") } });
        Assert.Equal("OK", result.Single(r => r.Route == A.Name).Outcome);
        Assert.Equal("未実行", result.Single(r => r.Route == B.Name).Outcome);
        Assert.Equal(2, result.Single(r => r.Route == B.Name).Position);
        Assert.Single(p.Calls, c => c.StartsWith("set:"));
    }
    [Fact]
    public async Task ClosedDisplayDuringJudgmentCannotPassAndStillRestores()
    {
        var p = new FakePanel(A);
        var result = await new TrialRunner(p, new FakeClock()).RunAsync(new Source(Row(1, A)), "TH999", (_, _) =>
        { p.VisualsOpen = false; return Task.FromResult(new TrialVisualDecision(true, "")); }, CancellationToken.None);
        Assert.Equal("NG", result.Single().Outcome);
        Assert.Contains("restore:" + A.Name, p.Calls);
    }
    [Fact]
    public async Task SharedSignalNeedsIndependentCentralCorroboration()
    {
        var proof = new TrialTransition(new("Signals", "TH999_CHILD", "Phase"), "1", TrialTransition.Proceed);
        var route = A with { Corroboration = new[] { proof } };
        var p = new FakePanel(route);
        var result = await Run(p, new FakeClock(), Row(1, route));
        Assert.Contains("15秒タイムアウト", result.Single().Reason);
    }

    [Fact]
    public async Task PointReachingTargetAtDeadlineCannotUseEarlierSignalEvidence()
    {
        var point=new TrialField("Points","TH999_W21","State");
        var route=A with {RequiredStates=new Dictionary<TrialField,string>{[point]="1"}};
        var p=new FakePanel(route);p.Set(point,"0");
        var clock=new FakeClock();clock.OnDelay=()=>{if(clock.Now.TotalSeconds>=15)p.Set(point,"1");};
        var results=await Run(p,clock,Row(1,route));
        Assert.Contains("15秒タイムアウト",results.Single().Reason);
    }

    [Fact]
    public async Task InitiallySecuredSiblingIsSkippedWithoutBlockingIndependentOperation()
    {
        var panel = new FakePanel(A, B);
        panel.Set(new("Routes", A.Name, "IsRouteSecured"), "1");
        var result = await Run(panel, new FakeClock(), Row(1, A, B));
        Assert.Equal("未実行", result.Single(r => r.Route == A.Name).Outcome);
        Assert.Equal("OK", result.Single(r => r.Route == B.Name).Outcome);
        Assert.DoesNotContain("set:" + A.Name, panel.Calls);
    }

    [Fact]
    public async Task AllPolicySkipsRetainDuplicatesWithoutConnectionSessionOrJudgment()
    {
        var panel = new FakePanel { CanOperate = false };
        var row = Row(7) with { Skipped = new[] { new TrialSkip(B.Name, 0, TrialSkip.GuidanceReason, "Skip"), new TrialSkip(A.Name, 2, TrialSkip.GuidanceReason, "Skip") } };
        var results = await new TrialRunner(panel).RunAsync(new Source(row, row with { SourceRow = 8 }), "TH999", (_, _) => throw new Exception("Skip must not ask for judgment"), CancellationToken.None);
        Assert.Equal(4, results.Count);
        Assert.Equal(new[] { A.Name, A.Name, B.Name, B.Name }, results.Select(r => r.Route));
        Assert.All(results, r => { Assert.Equal("Skip", r.Outcome); Assert.Null(r.VisualOk); Assert.Null(r.LightChanged); Assert.Null(r.TrackChanged); });
        Assert.Empty(panel.Calls);
        Assert.Equal(0, panel.Sessions);
    }
    [Fact]
    public async Task PolicySkipAndOtherUnexecutedReasonsStaySeparateFromNormalJudgment()
    {
        var panel = new FakePanel(A);
        var results = await Run(panel, new FakeClock(), Row(1, A) with { Skipped = new[] {
            new TrialSkip(B.Name, 1, TrialSkip.GuidanceReason, "Skip"), new TrialSkip(C.Name, 2, "設備対応未確認") } });
        Assert.Equal(new[] { "OK", "Skip", "未実行" }, results.Select(r => r.Outcome));
        Assert.Single(panel.Calls, c => c.StartsWith("set:"));
        Assert.Contains("restore:" + A.Name, panel.Calls);
    }
    private static Task<IReadOnlyList<TrialResult>> Run(FakePanel panel, FakeClock clock, params TrialRow[] rows)
        => new TrialRunner(panel, clock).RunAsync(new Source(rows), "TH999", Ok, CancellationToken.None);
    private sealed class Source(params TrialRow[] rows) : IPointTrialSource
    {
        public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<TrialRow>>(rows);
    }
    private sealed class FakeClock : ITrialClock
    {
        public TimeSpan Now { get; private set; }
        public Action? OnDelay;
        public void Advance(TimeSpan duration) => Now += duration;
        public async Task DelayAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); Advance(TimeSpan.FromMilliseconds(50)); OnDelay?.Invoke(); await Task.Yield(); }
    }
    private sealed class FakePanel : ITrialPanel
    {
        private readonly Dictionary<TrialField, string> data = new();
        private readonly TrialRoute[] routes;
        public List<string> Calls { get; } = new();
        public bool CanOperate { get; set; } = true;
        public bool VisualsOpen = true;
        public bool HasCurrentVisuals(IEnumerable<TrialVisual> parts) => VisualsOpen;
        public bool ChangeOnPress = true, AutoDrop, DelayPressNotification, FailRecovery, MissingVisual, KeepPointOnRestore, RenderIntermediate, RenderLights = true, RenderTracks = true;
        public string? FailRoute, UnchangedRoute;
        public Action<TrialRoute>? OnSet;
        public TrialFrame Frame;
        public TrialFrame Current => Frame;
        public int Sessions;
        public IDisposable? TryBeginTrial(string station) { Sessions++; return new NoopSession(); }
        private sealed class NoopSession : IDisposable { public void Dispose() { } }
        public event Action<TrialFrame>? Received;
        public FakePanel(params TrialRoute[] routes)
        {
            this.routes = routes;
            foreach (var r in routes)
            {
                data[new("Routes", r.Name, "LeverName")] = r.Lever; data[new("Routes", r.Name, "LeverState")] = r.Direction.ToString();
                data[new("Routes", r.Name, "DestinationButtonName")] = r.Destination ?? ""; data[new("Routes", r.Name, "IsRouteSecured")] = "0";
                data[new("PhysicalLevers", r.Lever, "State")] = "1";
                if (r.Destination != null) data[new("PhysicalButtons", r.Destination, "IsRaised")] = "0";
                foreach (var e in r.Evidence.Concat(r.Corroboration)) data[e.Field] = e.Before;
            }
            Frame = new(1, 1, true, true, true, new Dictionary<TrialField, string>(data));
        }
        public void Set(TrialField field, string value) { data[field] = value; Publish(); }
        public void Flush() => Publish();
        private void Publish() { Frame = Frame with { Sequence = Frame.Sequence + 1, Values = new Dictionary<TrialField, string>(data) }; Received?.Invoke(Frame); }
        public void Change(TrialRoute r) { foreach (var e in r.Evidence) data[e.Field] = e.After == TrialTransition.Proceed ? "3" : e.After; Publish(); }
        public string? Validate(TrialRoute r) => null;
        public Task<bool> OperateAsync(TrialRoute r, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (restore && r.CancelLayer != null) Calls.Add("cancel:" + r.CancelLayer);
            Calls.Add((restore ? "restore:" : "set:") + r.Name);
            if (restore && FailRecovery) return Task.FromResult(false);
            data[new("PhysicalLevers", r.Lever, "State")] = restore ? "1" : r.Direction.ToString();
            if (restore) { data[new("Routes", r.Name, "IsRouteSecured")] = "0"; foreach (var e in routes.Where(x => x.OperationRoute == r.OperationRoute).SelectMany(x => x.Evidence.Concat(x.Corroboration))) if (!KeepPointOnRestore || e.Field.Collection != "Points") data[e.Field] = e.Before; }
            Publish(); if (!restore) OnSet?.Invoke(r);
            return Task.FromResult(restore || r.Name != FailRoute);
        }
        public Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls.Add((pressed ? "press:" : "release:") + name);
            data[new("PhysicalButtons", name, "IsRaised")] = pressed && !AutoDrop ? "1" : "0";
            var route = routes.First(r => r.Destination == name);
            if (pressed) { data[new("Routes", route.Name, "IsRouteSecured")] = "1"; if (ChangeOnPress) foreach (var e in route.Evidence) data[e.Field] = e.After == TrialTransition.Proceed ? "3" : e.After; }
            if (!pressed || !DelayPressNotification) Publish(); return Task.FromResult(true);
        }
        public Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(IEnumerable<TrialVisual> parts, CancellationToken token)
        {
            var values = (MissingVisual ? parts.Skip(1) : parts).ToDictionary(p => p, p =>
            {
                var route = routes.Single(r => r.Lights.Contains(p) || r.Tracks.Contains(p));
                return route.Name != UnchangedRoute && (p.Part == "TrackLight" ? RenderTracks : RenderLights) && route.Evidence.Any(e => RenderIntermediate ? Current.Get(e.Field) != e.Before : e.Matches(Current.Get(e.Field))) ? "rendered-lit" : "rendered-dark";
            });
            return Task.FromResult<IReadOnlyDictionary<TrialVisual, string>>(values);
        }
    }
}
