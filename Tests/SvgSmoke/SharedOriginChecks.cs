using System.IO;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

internal static class SharedOriginChecks
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    internal static void Run(string output, Action<bool, string> check)
    {
        string file = Path.Combine(output, "shared-origin-fixture.svg");
        File.WriteAllText(file, """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:i="http://www.inkscape.org/namespaces/inkscape" width="200" height="100">
              <g i:groupmode="layer" i:label="TH99_11"><rect i:label="Lever_Handle" width="10" height="30"/></g>
              <g i:groupmode="layer" i:label="TH99_11R"><g i:label="SquareButton"><rect i:label="ButtonLamp" width="22" height="18" fill="#C4BEB4"/></g></g>
              <g i:groupmode="layer" i:label="TH99_22L_1P"><g i:label="SquareButton"><rect i:label="ButtonUpperLamp" width="22" height="9"/><rect i:label="ButtonLowerLamp" y="9" width="22" height="9"/></g></g>
              <g i:groupmode="layer" i:label="TH99_3P"><g i:label="SquareButton"><rect i:label="ButtonLamp" width="22" height="18"/></g></g>
              <g i:groupmode="layer" i:label="TH99_1P"><rect i:label="Button" width="10" height="10"/></g>
              <g i:groupmode="layer" i:label="TH99_DP"><rect i:label="Button" width="10" height="10"/></g>
            </svg>
            """);
        var clock = new TestClock();
        var local = new SvgPanelLoader().Load(file);
        var remote = new SvgPanelLoader().Load(file);
        var sender = new SvgPanelController(local, clock: clock);
        var observer = new SvgPanelController(remote, clock: clock);
        var localSounds = new List<string>(); var remoteSounds = new List<string>();
        sender.SoundRequested += localSounds.Add; observer.SoundRequested += remoteSounds.Add;
        SvgPart Layer(SvgPanelDocument doc, string name) => doc.Layers.Single(l => l.Label == name);
        var localSource = Layer(local, "TH99_11R"); var remoteSource = Layer(remote, "TH99_11R");
        var localLever = Layer(local, "TH99_11"); var remoteLever = Layer(remote, "TH99_11");
        var localDestination = Layer(local, "TH99_22L_1P"); var remoteDestination = Layer(remote, "TH99_22L_1P");
        void Apply(ReceiveSnapshot state) { sender.Apply(state); observer.Apply(state); }
        void Clear() { localSounds.Clear(); remoteSounds.Clear(); }
        void Reset() { sender.ResetOriginPresentation(); observer.ResetOriginPresentation(); Apply(State()); Clear(); }

        Apply(State()); Clear();
        var squareOperation = sender.CreateOperation(localSource, false, false);
        sender.SetLegacyButtonPressed(localSource, true); sender.SetLegacyButtonPressed(localSource, false);
        sender.RememberLocalOperation(localSource, squareOperation);
        Apply(State()); // 応答より前に古い受信値が届いても操作元は保持する。
        Clear(); Apply(State(position: 2));
        check(local.GetState(localSource).ButtonLamp && local.GetState(localLever).LeverAngle == 0,
            "sender remembers square source and leaves conventional lever neutral");
        check(remote.GetState(remoteLever).LeverAngle == 0 && !remote.GetState(remoteSource).ButtonLamp && remoteSounds.Count == 0,
            "observer holds both shared origin displays and sound until destination");
        check(localSounds.Count == 0, "square origin response does not repeat local click");
        sender.SetLegacyButtonPressed(localDestination, true); sender.SetLegacyButtonPressed(localDestination, false);
        Clear(); Apply(State(position: 2, squarePressed: true, secured: 1));
        check(remote.GetState(remoteSource).ButtonLamp && !remote.GetState(remoteDestination).ButtonLowerLamp
            && remote.GetState(remoteLever).LeverAngle == 0, "square destination resolves origin while holding destination lamp");
        check(remoteSounds.SequenceEqual(new[] { "pressButton.wav", "releaseButton.wav" }), "observer initially plays origin click only");
        check(localSounds.Count == 0, "sender destination echo stays silent");
        Apply(State(position: 2, secured: 1)); Clear();
        clock.Now += TimeSpan.FromMilliseconds(999); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 0 && !remote.GetState(remoteDestination).ButtonLowerLamp, "destination lamp and click wait one second");
        bool litAtSound = false;
        void ObserveLamp(string _) => litAtSound = remote.GetState(remoteDestination).ButtonLowerLamp;
        observer.SoundRequested += ObserveLamp;
        clock.Now += TimeSpan.FromMilliseconds(1); observer.FlushPendingOperationSounds();
        observer.SoundRequested -= ObserveLamp;
        check(litAtSound, "lamp is already lit when delayed destination sound is requested");
        check(remote.GetState(remoteDestination).ButtonLowerLamp && remoteSounds.SequenceEqual(new[] { "pressButton.wav", "releaseButton.wav" }), "destination lamp and click occur together at one second even after physical release");
        Clear(); observer.FlushPendingOperationSounds(); Apply(State(position: 2));
        check(remoteSounds.Count == 0, "destination sound occurs once and secured-only changes stay silent");

        Reset();
        var leverOperation = sender.CreateOperation(localLever, true, false);
        sender.RememberLocalOperation(localLever, leverOperation);
        Apply(State(position: 2));
        check(local.GetState(localLever).LeverAngle != 0 && !local.GetState(localSource).ButtonLamp,
            "sender remembers conventional lever and does not light square source");
        check(localSounds.Count == 1 && localSounds[0].StartsWith("switch_"), "sender uses conventional lever sound");
        Clear(); Apply(State(position: 2, conventionalPressed: true, secured: 2));
        check(remote.GetState(remoteLever).LeverAngle != 0 && !remote.GetState(remoteSource).ButtonLamp
            && remote.GetState(Layer(remote, "TH99_DP")).ButtonPressed, "conventional destination resolves observer to conventional controls");
        check(remoteSounds.Count == 1 && remoteSounds[0].StartsWith("switch_"), "observer plays conventional origin first");
        check(localSounds.Count == 1 && localSounds[0].StartsWith("push_"), "local conventional destination is not delayed");
        Clear(); Apply(State(position: 2, secured: 2));
        check(remoteSounds.Count == 0, "deferred conventional destination release does not sound early");
        clock.Now += TimeSpan.FromSeconds(1); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 2 && remoteSounds[0].StartsWith("push_") && remoteSounds[1].StartsWith("pull_"),
            "conventional destination sounds one second after origin");

        Reset(); Apply(State(position: 2)); Apply(State()); Clear();
        clock.Now += TimeSpan.FromSeconds(2); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 0 && remote.GetState(remoteLever).LeverAngle == 0 && !remote.GetState(remoteSource).ButtonLamp,
            "cancelled unresolved origin never plays deferred sounds");
        Apply(State(position: 2)); Apply(State(position: 2, squarePressed: true)); Apply(State()); Clear();
        clock.Now += TimeSpan.FromSeconds(2); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 0, "return to neutral cancels queued destination click");

        Reset(); Apply(State(position: 2)); Apply(State(position: 2, squarePressed: true, secured: 1));
        Apply(State(position: 2)); Clear(); clock.Now += TimeSpan.FromSeconds(2); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 0 && !remote.GetState(remoteDestination).ButtonLowerLamp,
            "route cancellation before due time drops destination lamp and sound together");

        Reset(); Apply(State(position: 2)); Apply(State(position: 2, squarePressed: true));
        observer.ResetOriginPresentation(); Clear(); clock.Now += TimeSpan.FromSeconds(2); observer.FlushPendingOperationSounds();
        check(remoteSounds.Count == 0, "mode change or disconnect clears queued click");
        Reset();
        var undo = sender.RememberLocalOperation(localSource, sender.CreateOperation(localSource, false, false));
        undo(); Apply(State(position: 2));
        check(!local.GetState(localSource).ButtonLamp && local.GetState(localLever).LeverAngle == 0,
            "failed send forgets local origin instead of guessing remote operation source");
        Reset();
        var olderFailure = sender.RememberLocalOperation(localSource, sender.CreateOperation(localSource, false, false));
        sender.RememberLocalOperation(localLever, sender.CreateOperation(localLever, true, false));
        olderFailure(); Apply(State(position: 2));
        check(local.GetState(localLever).LeverAngle != 0 && !local.GetState(localSource).ButtonLamp,
            "late failure of an older send does not erase newer operation source");
        Reset(); sender.RememberLocalOperation(localSource, sender.CreateOperation(localSource, false, false));
        clock.Now += TimeSpan.FromSeconds(6); Apply(State(position: 2));
        check(!local.GetState(localSource).ButtonLamp, "unacknowledged local choice expires");
        Reset();
        sender.RememberLocalOperation(localSource, sender.CreateOperation(localSource, false, false));
        Apply(State(position: 2)); Clear(); Apply(State(position: 2, conventionalPressed: true));
        check(local.GetState(localSource).ButtonLamp && local.GetState(localLever).LeverAngle == 0,
            "local source choice is not overwritten by a remote destination inference");

        Reset(); Apply(State(position: 2)); Clear(); Apply(State(position: 2, squarePressed: true, conventionalPressed: true));
        check(!remote.GetState(remoteSource).ButtonLamp && remote.GetState(remoteLever).LeverAngle == 0,
            "conflicting destination modes do not guess an origin mode");
        check(remoteSounds.Count == 0 && !remote.GetState(Layer(remote, "TH99_DP")).ButtonPressed
            && !remote.GetState(remoteDestination).ButtonLowerLamp, "unresolved conflicting destinations remain silent and held");
        Reset(); observer.Apply(State(position: 2, secured: 1), false); Clear(); clock.Now += TimeSpan.FromSeconds(2); observer.FlushPendingOperationSounds();
        check(remote.GetState(remoteSource).ButtonLamp && remoteSounds.Count == 0, "initial confirmed snapshot restores display silently");
    }
    private static ReceiveSnapshot State(int position = 1, bool squarePressed = false, bool conventionalPressed = false, int secured = 0)
    {
        var state = new ReceiveState();
        state.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = new[] { new { Name = "TH99_11", State = position }, new { Name = "TH99_22", State = 1 } },
            PhysicalButtons = new[] { new { Name = "TH99_1P", IsRaised = squarePressed ? 1 : 0 },
                new { Name = "TH99_DP", IsRaised = conventionalPressed ? 1 : 0 }, new { Name = "TH99_3P", IsRaised = 0 } },
            Routes = new[] {
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = secured == 1 ? 1 : 0 },
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_DP", IsRouteSecured = secured == 2 ? 1 : 0 },
                new { LeverName = "TH99_22", LeverState = 0, DestinationButtonName = "TH99_3P", IsRouteSecured = 0 }
            }
        }));
        return state.Snapshot;
    }
}
