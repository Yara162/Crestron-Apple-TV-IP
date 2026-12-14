using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.E2E;

/// <summary>
/// The controller against tests/e2e/fake_atv.py over real sockets (scenarios 1-5 of the Lua
/// tests/e2e/run.lua). Needs the venv from tools/setup_e2e.ps1; skipped without it.
/// </summary>
[Trait("Category", "E2E")]
[Collection(RealSocketsCollection.Name)]
public class CompanionE2ETests
{
    private const string PinPrompt = "Pairing… enter the PIN shown on the TV";

    private static void Check(bool ok, string what, string detail = "") => Assert.True(ok, what + (detail == "" ? "" : "\n" + detail));

    private static string Slot(RecordingView v, int n) => v.AppSlots.TryGetValue(n, out var s) ? s : "";

    private static string Status(FakeAppleTvRig.Scheduled run, RecordingView view) => run.Read(() => view.StatusText);

    /// <summary>Pairs with PIN 1111 and waits for Connected; returns the saved credential string.</summary>
    private static string PairAndConnect(FakeAppleTvRig rig, AppleTvController c, RecordingView view, FakeAppleTvRig.Scheduled run)
    {
        c.Start();
        Check(run.Wait(() => view.StatusText == "Not paired", 10), "starts as Not paired", Status(run, view));
        c.Pair();
        Check(run.Wait(() => view.StatusText == PinPrompt, 10), "asks for the PIN", Status(run, view));
        c.SubmitPin("1111");
        Check(run.Wait(() => view.StatusText == "Connected", 180), "pairs and connects", Status(run, view));
        return run.Read(() => view.CredentialsShown);
    }

    [E2EFact]
    public void Scenario1_pair_with_PIN_then_remote_media_apps_and_keyboard()
    {
        using var rig = new FakeAppleTvRig();
        var (c, view, run) = rig.NewController();
        string creds = PairAndConnect(rig, c, view, run);
        Check(creds != null && creds.Length > 100, "credentials saved", creds);
        Check(run.Read(() => view.IsConnected), "Connected LED on");
        Check(File.ReadAllText(Path.Combine(rig.DataDir, "127_0_0_1.txt")) == creds, "credentials written to the file");

        c.Key(RemoteKey.Up, true); c.Key(RemoteKey.Up, false);
        c.Key(RemoteKey.Select, true); c.Key(RemoteKey.Select, false);
        rig.WaitEvent("HID 6 2", 10);
        string ev = rig.Events;
        Check(ev.Contains("HID 1 1") && ev.Contains("HID 1 2") && ev.Contains("HID 6 1") && ev.Contains("HID 6 2"),
            "fake received Up and Select press/release", ev);
        Check(ev.Contains("PAIRED") && ev.Contains("VERIFIED") && !ev.Contains("ERROR"), "fake verified pairing and session", ev);

        Check(run.Wait(() => Slot(view, 3) != "", 10), "app slots filled");
        Check(run.Read(() => view.AppSlots[1] + "," + view.AppSlots[2] + "," + view.AppSlots[3]) == "TV,YouTube,Plex", "slots pre-filled TV, YouTube, Plex");

        c.LaunchApp(1);
        c.Next();
        c.Key(RemoteKey.VolumeUp, true); c.Key(RemoteKey.VolumeUp, false);
        rig.WaitEvent("HID 8 2", 10);
        ev = rig.Events;
        Check(ev.Contains("LAUNCH com.apple.TVWatchList"), "App 1 opens TV", ev);
        Check(ev.Contains("MCC 3"), "Next sends media control 3", ev);
        Check(ev.Contains("HID 8 1") && ev.Contains("HID 8 2"), "Volume Up sends HID 8", ev);
        c.AssignAppSlot(3, "Settings");
        Check(run.Wait(() => view.AppSlots[3] == "Settings", 5), "choosing an app updates the slot");

        Check(run.Wait(() => (view.AvailabilityShown & MediaFlags.Volume) != 0, 5)
            && run.Read(() => (view.AvailabilityShown & MediaFlags.Play) != 0 && (view.AvailabilityShown & MediaFlags.Rewind) == 0),
            "availability follows the Apple TV's flags", run.Read(() => view.AvailabilityShown.ToString()));
        c.SkipForward();
        c.FastForward(true); c.FastForward(false);
        rig.WaitEvent("MCC 9", 5);
        ev = rig.Events;
        Check(ev.Contains("MCC 7 10.0"), "skip forward sends 10 s", ev);
        Check(ev.Contains("MCC 8") && ev.Contains("MCC 9"), "fast forward begins and ends", ev);

        c.KeyboardAppend("A");
        Check(FakeAppleTvRig.WaitUntil(() => rig.Log.Has("no text field"), 5) && !run.Read(() => view.KeyboardActive),
            "a key with no text field active does nothing");
        File.WriteAllText(Path.Combine(rig.WorkDir, "focus-text"), "1");
        c.KeyboardAppend("A");
        c.KeyboardAppend("b");
        Check(rig.WaitEvent("TEXT Ab", 10), "types Ab", rig.Events);
        Check(run.Wait(() => view.KeyboardText == "Ab" && view.KeyboardActive, 5), "keyboard text and active LED", run.Read(() => view.KeyboardText));
        c.KeyboardBackspace();
        Check(FakeAppleTvRig.WaitUntil(() => rig.Events.Contains("TEXT A\n"), 10), "Backspace removes one character", rig.Events);
        c.KeyboardSet("café");
        Check(rig.WaitEvent("TEXT café", 10), "Type & Enter replaces the text, including non-ASCII", rig.Events);
    }

    [E2EFact]
    public void Scenario2_restart_connects_from_the_credential_file()
    {
        using var rig = new FakeAppleTvRig();
        var (c1, view1, run1) = rig.NewController();
        string creds = PairAndConnect(rig, c1, view1, run1);
        Check(run1.Wait(() => Slot(view1, 3) != "", 10), "slots filled");
        c1.AssignAppSlot(3, "Settings");
        Check(run1.Wait(() => view1.AppSlots[3] == "Settings", 5), "slot 3 set");
        c1.Stop();

        var (c2, view2, run2) = rig.NewController();
        c2.Start();
        Check(run2.Wait(() => Slot(view2, 3) == "Settings" && Slot(view2, 1) == "TV", 5)
            || run2.Wait(() => view2.StatusText == "Connected", 30), "app choices restored before connecting");
        Check(run2.Wait(() => view2.StatusText == "Connected", 30), "connects from the credential file", Status(run2, view2));
        Check(run2.Read(() => view2.CredentialsShown) == creds, "credentials restored");
        Check(run2.Read(() => view2.AppSlots[3] == "Settings" && view2.AppSlots[1] == "TV"), "slot names restored");
    }

    [E2EFact]
    public void Scenario3_wrong_PIN_is_reported_and_keeps_the_old_credentials()
    {
        using var rig = new FakeAppleTvRig();
        var (c1, view1, run1) = rig.NewController();
        string creds = PairAndConnect(rig, c1, view1, run1);
        c1.Stop();

        var (c, view, run) = rig.NewController();
        c.Start();
        Check(run.Wait(() => view.StatusText == "Connected", 30), "connects", Status(run, view));
        c.Pair();
        Check(run.Wait(() => view.StatusText == PinPrompt, 10), "asks for the PIN", Status(run, view));
        c.SubmitPin("0000");
        Check(run.Wait(() => view.StatusText == "Wrong PIN", 120), "reports Wrong PIN", Status(run, view));
        Check(run.Read(() => view.CredentialsShown) == creds, "old credentials kept");
    }

    [E2EFact]
    public void Scenario4_dropped_connection_is_reported_then_reconnects()
    {
        using var rig = new FakeAppleTvRig();
        var (c1, view1, run1) = rig.NewController();
        PairAndConnect(rig, c1, view1, run1);
        c1.Stop();

        File.WriteAllText(Path.Combine(rig.WorkDir, "drop-next"), "1");
        var (c, view, run) = rig.NewController();
        c.Start();
        Check(run.Wait(() => view.StatusHistory.Any(s => s.StartsWith("Connection lost")), 30), "reports the dropped connection", Status(run, view));
        Check(run.Wait(() => view.StatusText == "Connected", 60), "reconnects", Status(run, view));
        Check(rig.Events.Contains("DROPPED"), "fake saw the drop", rig.Events);
    }

    [E2EFact]
    public void Scenario5_credentials_for_a_different_Apple_TV_need_pairing()
    {
        using var rig = new FakeAppleTvRig();
        var (c1, view1, run1) = rig.NewController();
        string creds = PairAndConnect(rig, c1, view1, run1);
        c1.Stop();

        string bad = new string('3', 64) + creds.Substring(64);
        var (c, view, run) = rig.NewController(Path.Combine(rig.WorkDir, "other"));
        c.Start();
        c.SetCredentials(bad);
        Check(run.Wait(() => view.StatusText == "Pair required", 30), "reports Pair required", Status(run, view));
    }
}
