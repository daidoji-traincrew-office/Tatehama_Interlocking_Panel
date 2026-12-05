using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public sealed class PointTrialTests
{
    private static readonly TrialRoute A = SyntheticTrialSource.Route(1);
    private static readonly TrialRoute B = SyntheticTrialSource.Route(2, true);
    private static readonly TrialRoute C = SyntheticTrialSource.Route(3);

    [Fact]
    public async Task RunsAllRoutesInTheRowBeforeOneVisualJudgment()
    {
        var panel = new FakePanel(A, B);
        int judgments = 0;
        var results = await Run(panel, new FakeClock(), (row, _) =>
        {
            judgments++;
            Assert.Equal(new[] { $"Lever {B.Name}", $"Press {B.Destination}", $"Release {B.Destination}",
                $"Lever {A.Name}", $"Press {A.Destination}", $"Release {A.Destination}" }, panel.Calls);
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(10, B, A), Row(11, A) with { Station = "TH998" });

        Assert.Equal(1, judgments);
        Assert.Equal(new[] { A.Name, B.Name }, results.Select(result => result.Route));
        Assert.All(results, result =>
        {
            Assert.Equal("OK", result.Outcome);
            Assert.True(result.LightChanged);
            Assert.True(result.TrackChanged);
        });
        Assert.Equal(new[] { $"Restore {A.Name}", $"Restore {B.Name}" }, panel.Calls.TakeLast(2));
    }

    /// <summary>TH67の共有着点を、非同期の扛上と着点解除を待って次進路へ引き継ぐ。</summary>
    [Fact]
    public async Task SharedTh67DestinationWaitsForAsynchronousRouteAndButtonReset()
    {
        var first = new TrialRoute("TH67_25LC", "TH67_25", 0, "TH67_CP", "25L", null);
        var second = new TrialRoute("TH67_21L", "TH67_21", 0, "TH67_CP", "21L", null);
        var panel = new FakePanel(first, second) { AutoSecure = _ => false, DeferButtonRelease = true };
        var clock = new FakeClock();
        clock.OnDelay = () =>
        {
            if (clock.Now == TimeSpan.FromSeconds(1))
            {
                Assert.DoesNotContain($"Lever {second.Name}", panel.Calls);
                panel.Secure(first);
            }
            if (clock.Now == TimeSpan.FromSeconds(2))
            {
                Assert.Contains("Release TH67_CP", panel.Calls);
                Assert.DoesNotContain($"Lever {second.Name}", panel.Calls);
                panel.ConfirmButtonRelease("TH67_CP");
            }
            if (clock.Now == TimeSpan.FromSeconds(3)) panel.Secure(second);
            if (clock.Now == TimeSpan.FromSeconds(4)) panel.ConfirmButtonRelease("TH67_CP");
        };
        int judgments = 0;
        var row = new TrialRow(87, "TH67", "14", new[] { first, second });
        var results = await new TrialRunner(panel, clock).RunAsync(new Source(new[] { row }), "TH67", (_, _) =>
        {
            judgments++;
            Assert.Equal(new[] { $"Lever {first.Name}", "Press TH67_CP", "Release TH67_CP",
                $"Lever {second.Name}", "Press TH67_CP", "Release TH67_CP" }, panel.Calls);
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, CancellationToken.None);

        Assert.Equal(1, judgments);
        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Equal("OK", result.Outcome));
        Assert.Equal("0", panel.Current.Get("PhysicalButtons", "TH67_CP", "IsRaised"));
        Assert.Equal(new[] { $"Restore {second.Name}", $"Restore {first.Name}" }, panel.Calls.TakeLast(2));
    }

    /// <summary>てこなし総括先の扛上を待ち、操作元のてこだけを扱う。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitsForCentralTargetWithoutOperatingIt(bool targetSecured)
    {
        var target = B with { CentralSource = A.Name, Lever = "", Destination = null, OriginLayer = "" };
        var panel = new FakePanel(A, target);
        var clock = new FakeClock();
        clock.OnDelay = () =>
        {
            if (targetSecured && clock.Now == TimeSpan.FromSeconds(2)) panel.Secure(target);
        };
        int judgments = 0;
        var results = await Run(panel, clock, (_, _) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(2), clock.Now);
            judgments++;
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(1, A, target));

        Assert.Equal(2, results.Count);
        Assert.Equal(targetSecured ? 1 : 0, judgments);
        Assert.All(results, result => Assert.Equal(targetSecured ? "OK" : "NG", result.Outcome));
        if (!targetSecured) Assert.All(results, result => Assert.Contains(target.Name, result.Reason));
        Assert.Equal(new[] { $"Lever {A.Name}", $"Press {A.Destination}", $"Release {A.Destination}", $"Restore {A.Name}" }, panel.Calls);
    }

    [Fact]
    public async Task UnrelatedRouteCannotSatisfyWaitAndFifteenSecondsIsTooLate()
    {
        var panel = new FakePanel(A, B, C) { AutoSecure = route => route == B };
        var clock = new FakeClock();
        clock.OnDelay = () =>
        {
            if (clock.Now == TimeSpan.FromSeconds(2)) panel.Secure(C);
            if (clock.Now == TimeSpan.FromSeconds(15)) panel.Secure(A);
        };
        var checkedRows = new List<int>();
        var results = await Run(panel, clock, (row, _) =>
        {
            checkedRows.Add(row.SourceRow);
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(1, A), Row(2, B));

        Assert.Equal(TimeSpan.FromSeconds(15), clock.Now);
        Assert.Contains("15秒タイムアウト", results[0].Reason);
        Assert.Equal("NG", results[0].Outcome);
        Assert.Equal("OK", results[1].Outcome);
        Assert.Equal(new[] { 2 }, checkedRows);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BothSvgChangesAreRequired(bool lamp, bool track)
    {
        var panel = new FakePanel(A) { LightChanges = lamp, TrackChanges = track };
        var results = await Run(panel, new FakeClock(), (_, _) => throw new Xunit.Sdk.XunitException("目視判定を呼び出した"), Row(1, A));
        var result = Assert.Single(results);
        Assert.Equal("NG", result.Outcome);
        Assert.Equal(lamp, result.LightChanged);
        Assert.Equal(track, result.TrackChanged);
    }

    /// <summary>前進路の解除による軌道表示の消灯を、今回の点灯として数えない。</summary>
    [Fact]
    public async Task PreviousRouteTrackTurningOffCannotSatisfyInspection()
    {
        var panel = new FakePanel(A) { TrackChanges = false };
        panel.SetVisuals(false, true);
        var clock = new FakeClock();
        clock.OnDelay = () =>
        {
            if (clock.Now == TimeSpan.FromSeconds(1)) panel.SetVisuals(true, false);
        };
        int judgments = 0;
        var results = await Run(panel, clock, (_, _) =>
        {
            judgments++;
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(1, A));

        var result = Assert.Single(results);
        Assert.Equal("NG", result.Outcome);
        Assert.True(result.LightChanged);
        Assert.False(result.TrackChanged);
        Assert.Null(result.VisualOk);
        Assert.Equal(0, judgments);
    }

    /// <summary>操作前に点灯済みでも、消灯後の再点灯を表示灯と軌道で別々に保持する。</summary>
    [Fact]
    public async Task IndependentlyObservedRelightingSatisfiesInspection()
    {
        var panel = new FakePanel(A) { LightChanges = false, TrackChanges = false };
        panel.SetVisuals(true, true);
        var clock = new FakeClock();
        clock.OnDelay = () =>
        {
            if (clock.Now == TimeSpan.FromSeconds(1)) panel.SetVisuals(false, false);
            if (clock.Now == TimeSpan.FromSeconds(2)) panel.SetVisuals(true, false);
            if (clock.Now == TimeSpan.FromSeconds(3)) panel.SetVisuals(false, true);
        };
        int judgments = 0;
        var results = await Run(panel, clock, (_, _) =>
        {
            judgments++;
            Assert.Equal(TimeSpan.FromSeconds(3), clock.Now);
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(1, A));

        var result = Assert.Single(results);
        Assert.Equal("OK", result.Outcome);
        Assert.True(result.LightChanged);
        Assert.True(result.TrackChanged);
        Assert.True(result.VisualOk);
        Assert.Equal(1, judgments);
    }

    [Fact]
    public async Task MissingTargetMarksEveryNamedRouteInTheRowAndContinues()
    {
        var panel = new FakePanel(A, B);
        var results = await Run(panel, new FakeClock(), Ok,
            Row(1, A) with { Skipped = new[] { new TrialSkip(C.Name, 1, "着点が見つからない") } }, Row(2, B));

        Assert.Equal(new[] { A.Name, B.Name, C.Name }, results.Select(result => result.Route));
        Assert.Equal(new[] { "NG", "OK", "NG" }, results.Select(result => result.Outcome));
        Assert.Equal($"Lever {B.Name}", panel.Calls[0]);
        Assert.DoesNotContain($"Lever {A.Name}", panel.Calls);
    }

    /// <summary>初回が目視NGでも、同じ進路の次の行では操作だけを繰り返す。</summary>
    [Fact]
    public async Task RepeatedRouteOperatesWithoutInspectingAgainAfterVisualFailure()
    {
        var panel = new FakePanel(A) { ServerReleasesButton = true };
        var inspected = new List<int>();
        var results = await Run(panel, new FakeClock(), (row, _) =>
        {
            inspected.Add(row.SourceRow);
            return Task.FromResult(new TrialVisualDecision(false, ""));
        }, Row(1, A), Row(2, A), Row(3, A));

        Assert.Equal(new[] { 1 }, inspected);
        Assert.Equal(2, panel.Captures);
        Assert.Equal(new[] { "NG", "操作のみ", "操作のみ" }, results.Select(result => result.Outcome));
        Assert.Equal("目視NG", results[0].Reason);
        Assert.Null(results[1].VisualOk);
        Assert.Equal(new[] { $"Lever {A.Name}", $"Press {A.Destination}", $"Restore {A.Name}",
            $"Lever {A.Name}", $"Press {A.Destination}", $"Restore {A.Name}",
            $"Lever {A.Name}", $"Press {A.Destination}", $"Restore {A.Name}" }, panel.Calls);
    }

    /// <summary>初回と再登場が同じ行にあれば両方操作し、判定は初回の進路だけに付ける。</summary>
    [Fact]
    public async Task MixedRowAppliesJudgmentOnlyToTheNewRoute()
    {
        var panel = new FakePanel(A, B);
        var results = await Run(panel, new FakeClock(), (row, _) =>
        {
            if (row.SourceRow == 2)
                Assert.Equal(new[] { $"Lever {A.Name}", $"Press {A.Destination}", $"Release {A.Destination}",
                    $"Lever {B.Name}", $"Press {B.Destination}", $"Release {B.Destination}" }, panel.Calls.TakeLast(6));
            return Task.FromResult(new TrialVisualDecision(row.SourceRow == 1, ""));
        }, Row(1, A), Row(2, A, B));

        Assert.Equal(new[] { "OK", "操作のみ", "NG" }, results.Select(result => result.Outcome));
        Assert.Null(results[1].LightChanged);
        Assert.False(results[2].VisualOk);
    }

    /// <summary>再操作できない場合は初回判定を残し、操作の失敗を別に表示する。</summary>
    [Fact]
    public async Task RepeatedRouteReportsOperationalFailureWithoutChangingFirstResult()
    {
        var panel = new FakePanel(A);
        var results = await Run(panel, new FakeClock(), (_, _) =>
        {
            panel.AutoSecure = _ => false;
            return Task.FromResult(new TrialVisualDecision(true, ""));
        }, Row(1, A), Row(2, A));

        Assert.Equal(new[] { "OK", "操作NG" }, results.Select(result => result.Outcome));
        Assert.Contains("15秒タイムアウト", results[1].Reason);
        Assert.Null(results[1].VisualOk);
    }

    [Fact]
    public async Task StopsAdditionalOperationsWhenRestorationCannotBeConfirmed()
    {
        var panel = new FakePanel(A, B) { RestoreSucceeds = false };
        var results = await Run(panel, new FakeClock(), Ok, Row(1, A), Row(2, B));

        Assert.Equal(new[] { "NG", "未実行" }, results.Select(result => result.Outcome));
        Assert.Contains("復旧未確認", results[0].Reason);
        Assert.DoesNotContain($"Lever {B.Name}", panel.Calls);
    }

    [Fact]
    public async Task LeavesAlreadySecuredRouteAlone()
    {
        var panel = new FakePanel(A);
        panel.Secure(A);
        var results = await Run(panel, new FakeClock(), Ok, Row(1, A));
        Assert.Equal("NG", Assert.Single(results).Outcome);
        Assert.Empty(panel.Calls);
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
        hold.End();
        Assert.False(hold.Poll(TimeSpan.FromSeconds(10)));
        hold.Begin(2, 2, TimeSpan.FromSeconds(10));
        hold.End();
        Assert.False(hold.Poll(TimeSpan.FromSeconds(13)));
    }

    [Fact]
    public async Task SimulationPublishesBeforeReplyWithoutAnyTransport()
    {
        var simulation = new TrialSimulation();
        var events = new List<TrialFrame>();
        simulation.Received += events.Add;
        Assert.True(await simulation.SendAsync(PanelOperation.Lever(A.Lever, 2), CancellationToken.None));
        Assert.True(await simulation.SendAsync(PanelOperation.Button(A.Destination!, true), CancellationToken.None));
        Assert.Equal("1", events.Last().Get("Routes", A.Name, "IsRouteSecured"));
        Assert.Equal("true", events.Last().Get("TrackCircuits", "TH999_1T", "Lock"));
    }

    /// <summary>合成駅の試験行を組み立てる。</summary>
    private static TrialRow Row(int row, params TrialRoute[] routes) => new(row, SyntheticTrialSource.Station, row.ToString(), routes);

    /// <summary>目視OKを返す。</summary>
    private static Task<TrialVisualDecision> Ok(TrialRow row, CancellationToken token) => Task.FromResult(new TrialVisualDecision(true, ""));

    /// <summary>指定した行で実行器を起動する。</summary>
    private static Task<IReadOnlyList<TrialResult>> Run(FakePanel panel, FakeClock clock,
        Func<TrialRow, CancellationToken, Task<TrialVisualDecision>> judge, params TrialRow[] rows) =>
        new TrialRunner(panel, clock).RunAsync(new Source(rows), SyntheticTrialSource.Station, judge, CancellationToken.None);

    /// <summary>試験用に渡された行を返す。</summary>
    private sealed class Source(TrialRow[] rows) : IPointTrialSource
    {
        public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TrialRow>>(rows);
    }

    /// <summary>プログラムの待機を実時間なしで進める。</summary>
    private sealed class FakeClock : ITrialClock
    {
        public TimeSpan Now { get; private set; }
        public Action? OnDelay { get; set; }

        public Task DelayAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Now += TimeSpan.FromSeconds(1);
            OnDelay?.Invoke();
            return Task.CompletedTask;
        }
    }

    /// <summary>定時配信と盤面の変化を独立に再現する。</summary>
    private sealed class FakePanel : ITrialPanel
    {
        private readonly TrialRoute[] routes;
        private readonly Dictionary<TrialField, string> values = new();
        private long sequence;
        private bool lamp, track;

        public FakePanel(params TrialRoute[] routes)
        {
            this.routes = routes;
            foreach (var route in routes)
            {
                values[new("Routes", route.Name, "IsRouteSecured")] = "0";
                values[new("PhysicalLevers", route.Lever, "State")] = "1";
                values[new("PhysicalButtons", route.Destination!, "IsRaised")] = "0";
            }
        }

        public List<string> Calls { get; } = new();
        public Func<TrialRoute, bool> AutoSecure { get; set; } = _ => true;
        public int Captures { get; private set; }
        public bool LightChanges { get; init; } = true;
        public bool TrackChanges { get; init; } = true;
        public bool ServerReleasesButton { get; init; }
        public bool DeferButtonRelease { get; init; }
        public bool RestoreSucceeds { get; init; } = true;
        public bool CanOperate => true;
        public TrialFrame Current => new(1, sequence, true, true, true, new Dictionary<TrialField, string>(values));
        public event Action<TrialFrame>? Received;

        /// <summary>試験用の操作セッションを返す。</summary>
        public IDisposable TryBeginTrial(string station, IReadOnlyList<TrialRoute> routes) => new Session();
        public string? Validate(TrialRoute route) => null;

        public void Secure(TrialRoute route)
        {
            values[new("Routes", route.Name, "IsRouteSecured")] = "1";
            lamp |= LightChanges;
            track |= TrackChanges;
            Publish();
        }

        /// <summary>進路の扛上とは独立した盤面表示の遅延変化を再現する。</summary>
        public void SetVisuals(bool lightOn, bool trackOn)
        {
            lamp = lightOn;
            track = trackOn;
            Publish();
        }

        public Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            Calls.Add($"{(restore ? "Restore" : "Lever")} {route.Name}");
            if (restore && !RestoreSucceeds) return Task.FromResult(false);
            values[new("PhysicalLevers", route.Lever, "State")] = restore ? "1" : route.Direction.ToString();
            if (restore)
            {
                values[new("Routes", route.Name, "IsRouteSecured")] = "0";
                foreach (var follower in routes.Where(r => r.CentralSource == route.Name))
                    values[new("Routes", follower.Name, "IsRouteSecured")] = "0";
                lamp = track = false;
            }
            Publish();
            return Task.FromResult(true);
        }

        public Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            Calls.Add($"{(pressed ? "Press" : "Release")} {name}");
            if (!pressed && DeferButtonRelease) return Task.FromResult(true);
            if (pressed && values[new("PhysicalButtons", name, "IsRaised")] != "0") return Task.FromResult(false);
            values[new("PhysicalButtons", name, "IsRaised")] = pressed && !ServerReleasesButton ? "1" : "0";
            var route = pressed ? routes.Single(r => r.Destination == name
                && values[new("PhysicalLevers", r.Lever, "State")] == r.Direction.ToString()
                && values[new("Routes", r.Name, "IsRouteSecured")] == "0") : null;
            if (route != null && AutoSecure(route)) Secure(route);
            else Publish();
            return Task.FromResult(true);
        }

        /// <summary>操作応答より遅れた着点解除の定時配信を再現する。</summary>
        public void ConfirmButtonRelease(string name)
        {
            values[new("PhysicalButtons", name, "IsRaised")] = "0";
            Publish();
        }

        public Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(CancellationToken token)
        {
            Captures++;
            return Task.FromResult<IReadOnlyDictionary<TrialVisual, string>>(new Dictionary<TrialVisual, string>
            {
                [new("別設備の表示灯", "OtherLight")] = lamp ? "1" : "0",
                [new("別設備の軌道", "TrackLight")] = track ? "2" : "0"
            });
        }

        private void Publish()
        {
            sequence++;
            Received?.Invoke(Current);
        }

        private sealed class Session : IDisposable
        {
            public void Dispose() { }
        }
    }
}
