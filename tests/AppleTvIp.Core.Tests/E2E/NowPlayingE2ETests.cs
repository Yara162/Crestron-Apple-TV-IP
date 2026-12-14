using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.E2E;

/// <summary>
/// Now Playing against tests/e2e/fake_atv.py over real sockets (scenarios 6-7 of the Lua
/// tests/e2e/run.lua). Needs the venv from tools/setup_e2e.ps1; skipped without it.
/// </summary>
[Trait("Category", "E2E")]
[Collection(RealSocketsCollection.Name)]
public class NowPlayingE2ETests
{
    private static void Check(bool ok, string what, string detail = "") => Assert.True(ok, what + (detail == "" ? "" : "\n" + detail));

    [E2EFact]
    public void Scenario6_two_step_pairing_metadata_transport_seek_and_airplay_drop()
    {
        using var rig = new FakeAppleTvRig();
        var (c, view, run) = rig.NewController(nowPlaying: true);
        c.Start();
        string Np() => run.Read(() => view.NowPlayingStatusText);
        string St() => run.Read(() => view.StatusText);
        NowPlayingView V() => run.Read(() => view.NowPlayingShown);

        Check(run.Wait(() => view.NowPlayingStatusText == "Pair to enable Now Playing", 30), "reads 'Pair to enable Now Playing' before pairing", Np());
        c.Pair();
        Check(run.Wait(() => view.StatusText == "Pairing… enter PIN 1 of 2 shown on the TV", 10), "asks for PIN 1 of 2", St());
        c.SubmitPin("1111");
        Check(run.Wait(() => view.StatusText == "Pairing… enter PIN 2 of 2 shown on the TV", 180), "asks for PIN 2 of 2", St());
        c.SubmitPin("1111");
        Check(run.Wait(() => view.StatusText == "Connected", 180), "pairs both and connects", St());
        Check(run.Read(() => view.AirPlayCredentialsShown)?.Length > 100, "AirPlay credentials saved");
        string apCreds = run.Read(() => view.AirPlayCredentialsShown);
        Check(File.Exists(Path.Combine(rig.DataDir, "127_0_0_1.txt")) && File.ReadAllText(Path.Combine(rig.DataDir, "127_0_0_1-airplay.txt")) == apCreds,
            "both credential files written");
        Check(run.Wait(() => view.NowPlayingStatusText == "Connected", 60), "Now Playing connects", Np());
        Check(run.Read(() => view.NowPlayingConnectedShown), "Now Playing LED on");
        Check(run.Wait(() => view.NowPlayingShown != null && view.NowPlayingShown.Title != "", 20), "metadata arrives");
        var v = V();
        string all = string.Join(" | ", v.Title, v.Artist, v.Album, v.Genre, v.App);
        Check(v.Title == "Acid Pogo (feat. Sofiloud)" && v.Artist == "Steve Aoki & Reinier Zonneveld"
            && v.Album == "Acid Pogo (feat. Sofiloud) - Single" && v.Genre == "Techno" && v.App == "com.apple.TVMusic",
            "title, artist, album, genre, app", all);
        Check(v.State == "Playing" && v.DurationText == "2:02" && run.Wait(() => view.NowPlayingShown.RepeatState == 0, 5) && v.Shuffle,
            "state, duration, repeat, shuffle shown", v.State + " " + v.DurationText + " " + v.RepeatState + " " + v.Shuffle);
        Check(run.Wait(() => view.NowPlayingShown.Position >= 14, 6) && run.Read(() => view.NowPlayingShown.Progress) > 100,
            "position advances from 0:12", run.Read(() => view.NowPlayingShown.PositionText + " " + view.NowPlayingShown.Progress));
        string ev = rig.Events;
        Check(ev.Contains("AP PAIRED") && ev.Contains("AP VERIFIED") && ev.Contains("AP RECORD") && ev.Contains("AP EVENT OK")
            && ev.Contains("AP DEVICE_INFO Apple TV to Crestron IP Plugin") && ev.Contains("AP UPDATES") && !ev.Contains("ERROR"),
            "fake saw the AirPlay session set up", ev);
        Check(rig.WaitEvent("AP FEEDBACK", 5), "feedback keeps the session alive");

        c.NpNext();
        Check(run.Wait(() => view.NowPlayingShown.Title == "Next Song", 10) && rig.Events.Contains("NP COMMAND 5"), "Next changes the title", V().Title);
        c.NpPlayPause();
        Check(run.Wait(() => view.NowPlayingShown.State == "Paused", 10) && rig.Events.Contains("NP COMMAND 3"), "Play/Pause gives Paused", V().State);
        // run.lua drags the 0-1000 seek bar to 500 (half the track); the same fraction on the 0-65535 scale.
        c.NpSeekProgress((int)Math.Round(500 / 1000.0 * 65535));
        Check(rig.WaitEvent("NP SEEK 61.2", 10), "seeking to half the track", rig.Events);
        c.NpRepeat();
        c.NpShuffle();
        Check(rig.WaitEvent("NP REPEAT 3", 10) && rig.WaitEvent("NP SHUFFLE 1", 10), "Repeat and Shuffle step to All and Off", rig.Events);

        File.WriteAllText(Path.Combine(rig.WorkDir, "drop-airplay"), "1");
        Check(run.Wait(() => view.NowPlayingStatusText.StartsWith("Lost"), 15), "AirPlay drop is reported", Np());
        Check(St() == "Connected", "the remote stays connected", St());
        int ups = rig.Count("HID 1 1");
        c.Key(RemoteKey.Up, true); c.Key(RemoteKey.Up, false);
        Check(FakeAppleTvRig.WaitUntil(() => rig.Count("HID 1 1") > ups, 10), "remote keys still work during the drop");
        Check(run.Wait(() => view.NowPlayingStatusText == "Connected", 30) && run.Wait(() => view.NowPlayingShown.Title != "", 10),
            "Now Playing reconnects", Np());
    }

    [E2EFact]
    public void Scenario7_restart_uses_both_credential_files_and_Unpair_clears_both()
    {
        using var rig = new FakeAppleTvRig();
        var (c1, view1, run1) = rig.NewController(nowPlaying: true);
        c1.Start();
        Check(run1.Wait(() => view1.NowPlayingStatusText == "Pair to enable Now Playing", 30), "starts unpaired");
        c1.Pair();
        Check(run1.Wait(() => view1.StatusText == "Pairing… enter PIN 1 of 2 shown on the TV", 10), "PIN 1 asked");
        c1.SubmitPin("1111");
        Check(run1.Wait(() => view1.StatusText == "Pairing… enter PIN 2 of 2 shown on the TV", 180), "PIN 2 asked");
        c1.SubmitPin("1111");
        Check(run1.Wait(() => view1.StatusText == "Connected" && view1.NowPlayingStatusText == "Connected", 180), "paired and connected");
        string apCreds = run1.Read(() => view1.AirPlayCredentialsShown);
        c1.Stop();

        var (c, view, run) = rig.NewController(nowPlaying: true);
        c.Start();
        Check(run.Wait(() => view.StatusText == "Connected", 30), "connects", run.Read(() => view.StatusText));
        Check(run.Wait(() => view.NowPlayingStatusText == "Connected" && view.NowPlayingShown != null && view.NowPlayingShown.Title != "", 60),
            "Now Playing connects from the AirPlay credential file", run.Read(() => view.NowPlayingStatusText));
        Check(run.Read(() => view.AirPlayCredentialsShown) == apCreds, "AirPlay credentials restored");
        c.Unpair();
        Check(run.Wait(() => view.StatusText == "Not paired" && view.AirPlayCredentialsShown == "" && view.NowPlayingStatusText == "Pair to enable Now Playing"
            && view.NowPlayingShown != null && view.NowPlayingShown.Title == "", 10),
            "Unpair clears both", run.Read(() => view.StatusText + " / " + view.NowPlayingStatusText));
    }
}
