using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Module;
using AppleTvIp.Core.Tests.Companion;
using AppleTvIp.Core.Tests.Controller;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Module;

public class ModuleBridgeTests
{
    private sealed class Sink : IJoinSink
    {
        public Dictionary<ushort, bool> D { get; } = new();
        public Dictionary<ushort, ushort> A { get; } = new();
        public Dictionary<ushort, string> T { get; } = new();
        public void Digital(ushort id, bool value) => D[id] = value;
        public void Analog(ushort id, ushort value) => A[id] = value;
        public void Text(ushort id, string value) => T[id] = value;
    }

    private static (ModuleBridge Bridge, Sink Sink) Outputs()
    {
        var sink = new Sink();
        return (new ModuleBridge(sink, new ManualScheduler()), sink);
    }

    private static OpackDict Content(OpackDict m) => (OpackDict)m["_c"];

    private static (ControllerHarness H, ModuleBridge Bridge) ConnectedBridge()
    {
        var h = ControllerHarness.Connected();
        var bridge = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        bridge.Started();
        return (h, bridge);
    }

    // ---------------------------------------------------------------- outputs

    [Fact]
    public void Status_and_connected_map_to_their_joins()
    {
        var (b, s) = Outputs();
        b.Status(StatusCode.Initializing, "Discovering…");
        b.Connected(true);
        b.PinNeeded(true);
        b.DeviceName("Living Room");
        b.Credentials("aa:bb");
        b.AirPlayCredentials("cc:dd");
        b.Keyboard(true, "abc");
        b.Keyboard(false, null); // unchanged text
        b.NowPlayingConnected(true);
        b.NowPlayingStatus("Connected");
        b.AppCount(106);
        b.Availability(MediaFlags.Play | MediaFlags.Next | MediaFlags.Volume | MediaFlags.SkipBackward);
        Assert.Equal(5, s.A[Joins.StatusCode]);
        Assert.Equal("Discovering...", s.T[Joins.Status]);
        Assert.True(s.D[Joins.Connected]);
        Assert.True(s.D[Joins.PinNeeded]);
        Assert.Equal("Living Room", s.T[Joins.DeviceNameOut]);
        Assert.Equal("aa:bb", s.T[Joins.CredentialsOut]);
        Assert.Equal("cc:dd", s.T[Joins.AirPlayCredentialsOut]);
        Assert.False(s.D[Joins.KeyboardActive]);
        Assert.Equal("abc", s.T[Joins.KeyboardText]);
        Assert.True(s.D[Joins.NpConnected]);
        Assert.Equal("Connected", s.T[Joins.NpStatus]);
        Assert.Equal(106, s.A[Joins.AppCount]);
        var on = new[] { Joins.AvailPlay, Joins.AvailNext, Joins.AvailVolume, Joins.AvailSkipBack };
        foreach (var id in new[] { Joins.AvailPlay, Joins.AvailPause, Joins.AvailNext, Joins.AvailPrevious, Joins.AvailFastForward,
                     Joins.AvailRewind, Joins.AvailVolume, Joins.AvailSkipForward, Joins.AvailSkipBack })
        {
            Assert.Equal(on.Contains(id), s.D[id]);
        }
    }

    [Fact]
    public void App_names_and_installed_apps_map_to_their_ranges()
    {
        var (b, s) = Outputs();
        b.AppSlot(1, "TV");
        b.AppSlot(50, "Plex");
        b.AppSlot(51, "ignored");
        Assert.Equal("TV", s.T[101]);
        Assert.Equal("Plex", s.T[150]);
        Assert.False(s.T.ContainsKey(151));
        b.InstalledApps(new[] { "TV", "YouTube", "Plex" });
        Assert.Equal("TV", s.T[201]);
        Assert.Equal("Plex", s.T[203]);
        Assert.Equal("", s.T[204]);
        Assert.Equal("", s.T[250]);
        b.InstalledApps(new[] { "TV" });
        Assert.Equal("", s.T[202]);
    }

    [Fact]
    public void Now_playing_view_maps_to_np_joins()
    {
        var (b, s) = Outputs();
        b.NowPlaying(new NowPlayingView
        {
            App = "Music", Title = "Acid Pogo", Artist = "Steve Aoki & Reinier Zonneveld",
            Album = "Acid Pogo (feat. Sofiloud) - Single", Genre = "Techno", State = "Playing",
            PositionText = "1:02", DurationText = "2:02", Playing = true, Position = 62, Duration = 122,
            Progress = 32949, RepeatState = 2, Shuffle = true,
        });
        Assert.Equal("Music", s.T[Joins.NpApp]);
        Assert.Equal("Acid Pogo", s.T[Joins.NpTitle]);
        Assert.Equal("Steve Aoki & Reinier Zonneveld", s.T[Joins.NpArtist]);
        Assert.Equal("Acid Pogo (feat. Sofiloud) - Single", s.T[Joins.NpAlbum]);
        Assert.Equal("Techno", s.T[Joins.NpGenre]);
        Assert.Equal("Playing", s.T[Joins.NpState]);
        Assert.Equal("1:02", s.T[Joins.NpPositionText]);
        Assert.Equal("2:02", s.T[Joins.NpDurationText]);
        Assert.True(s.D[Joins.NpPlaying]);
        Assert.True(s.D[Joins.NpShuffleOn]);
        Assert.Equal(62, s.A[Joins.NpPosition]);
        Assert.Equal(122, s.A[Joins.NpDuration]);
        Assert.Equal(32949, s.A[Joins.NpProgress]);
        Assert.Equal(2, s.A[Joins.NpRepeatState]);
    }

    [Fact]
    public void Text_is_made_ascii_safe_and_capped_at_255_chars()
    {
        Assert.Equal("Beyoncé - Café ?...", ModuleBridge.ToSimpl("Beyoncé – Café ✓…"));
        Assert.Equal("'a' 'b' \"c\" d-e-f", ModuleBridge.ToSimpl("’a’ ‘b’ “c” d–e—f"));
        Assert.Equal("x?y", ModuleBridge.ToSimpl("x\U0001F600y")); // a surrogate pair is one "?"
        Assert.Equal("", ModuleBridge.ToSimpl(null));
        string capped = ModuleBridge.ToSimpl(new string('a', 300));
        Assert.Equal(255, capped.Length);
        Assert.Equal(new string('a', 252) + "...", capped);
        Assert.Equal(255, ModuleBridge.ToSimpl(new string('b', 255)).Length);
        var (b, s) = Outputs();
        b.NowPlaying(new NowPlayingView { Title = new string('t', 300) });
        Assert.Equal(new string('t', 252) + "...", s.T[Joins.NpTitle]);
    }

    [Fact]
    public void Analogs_are_clamped_to_65535()
    {
        var (b, s) = Outputs();
        b.NowPlaying(new NowPlayingView { Duration = 100000, Position = 70000, Progress = -5 });
        Assert.Equal(65535, s.A[Joins.NpDuration]);
        Assert.Equal(65535, s.A[Joins.NpPosition]);
        Assert.Equal(0, s.A[Joins.NpProgress]);
        b.AppCount(100000);
        Assert.Equal(65535, s.A[Joins.AppCount]);
    }

    // ---------------------------------------------------------------- inputs

    [Fact]
    public void Each_held_key_sends_press_then_release()
    {
        var (h, b) = ConnectedBridge();
        var keys = new (ushort Id, long Hid)[]
        {
            (Joins.InKeyUp, 1), (Joins.InKeyDown, 2), (Joins.InKeyLeft, 3), (Joins.InKeyRight, 4), (Joins.InKeyMenu, 5),
            (Joins.InKeySelect, 6), (Joins.InKeyHome, 7), (Joins.InKeyVolumeUp, 8), (Joins.InKeyVolumeDown, 9), (Joins.InKeyPlayPause, 14),
        };
        foreach (var (id, _) in keys)
        {
            b.DigitalIn(id, true);
            b.DigitalIn(id, false);
        }
        b.DigitalIn(Joins.InKeyRewind, true);
        b.DigitalIn(Joins.InKeyRewind, false);
        b.DigitalIn(Joins.InKeyFastForward, true);
        b.DigitalIn(Joins.InKeyFastForward, false);
        h.Pump();
        var hid = h.Peer.Named("_hidC").Select(m => (Opack.Int(Content(m)["_hidC"]), Opack.Int(Content(m)["_hBtS"]))).ToList();
        Assert.Equal(keys.SelectMany(k => new[] { (k.Hid, 1L), (k.Hid, 2L) }).ToList(), hid);
        Assert.Equal(new long[] { 10, 11, 8, 9 }, h.Peer.Named("_mcc").Select(m => Opack.Int(Content(m)["_mcc"])).ToArray());
    }

    [Fact]
    public void Other_digitals_act_on_the_rising_edge_only()
    {
        var (h, b) = ConnectedBridge();
        foreach (var id in new[] { Joins.InNext, Joins.InPrevious, Joins.InSkipForward, Joins.InSkipBack })
        {
            b.DigitalIn(id, true);
            b.DigitalIn(id, false);
        }
        h.Pump();
        Assert.Equal(new long[] { 3, 4, 7, 7 }, h.Peer.Named("_mcc").Select(m => Opack.Int(Content(m)["_mcc"])).ToArray());
    }

    [Fact]
    public void Keyboard_and_text_inputs_map_and_blank_text_is_ignored()
    {
        var (h, b) = ConnectedBridge();
        // No text field is up, so each keyboard call that reaches the controller logs "no text field".
        int Seen() { lock (h.Log.Lines) return h.Log.Lines.Count(l => l.Contains("no text field")); }
        b.TextIn(Joins.InKeyboardAppend, ""); // ignored
        b.TextIn(Joins.InPin, "  "); // ignored
        b.TextIn(Joins.InCredentials, ""); // ignored
        b.TextIn(Joins.InAirPlayCredentials, ""); // ignored
        h.Pump();
        Assert.Equal(0, Seen());
        b.TextIn(Joins.InKeyboardAppend, "A");
        b.TextIn(Joins.InKeyboardSet, "abc");
        b.DigitalIn(Joins.InKeyboardBackspace, true);
        b.DigitalIn(Joins.InKeyboardBackspace, false);
        b.DigitalIn(Joins.InKeyboardClear, true);
        h.Pump();
        Assert.True(Seen() >= 1);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void App_launch_array_maps_to_slots_1_to_50()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        var apps = Enumerable.Range(1, 50).Select(i => ("com.example.app" + i, "App " + i.ToString("00"))).ToArray();
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ =>
        {
            var d = new OpackDict();
            foreach (var (id, name) in apps) d[id] = name;
            return d;
        };
        h.Pump();
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        b.DigitalIn(Joins.InAppLaunchBase, true); // 100 is not a slot
        b.DigitalIn(Joins.InAppLaunchBase + 51, true);
        b.DigitalIn(Joins.InAppLaunchBase + 1, true);
        b.DigitalIn(Joins.InAppLaunchBase + 1, false);
        b.DigitalIn(Joins.InAppLaunchBase + 50, true);
        h.Pump();
        var ids = h.Peer.Named("_launchApp").Select(m => (string)Content(m)["_bundleID"]).ToList();
        Assert.Equal(2, ids.Count);
        // Pre-fill puts the installed apps in slots in label order.
        var order = h.View.InstalledAppsShown;
        Assert.Equal(h.View.AppSlots[1], order[0]);
        Assert.Equal(apps.Single(a => a.Item2 == h.View.AppSlots[1]).Item1, ids[0]);
        Assert.Equal(apps.Single(a => a.Item2 == h.View.AppSlots[50]).Item1, ids[1]);
    }

    private static (ControllerHarness H, string File) SavedSlotsHarness()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        string file = h.StorageKey + "-apps.txt";
        h.Files.Files[file] = "01=com.apple.TVWatchList\tTV\n";
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ =>
        {
            var d = new OpackDict();
            d["com.apple.TVWatchList"] = "TV";
            d["com.google.ios.youtube"] = "YouTube";
            d["com.netflix.Netflix"] = "Netflix";
            return d;
        };
        h.Pump();
        return (h, file);
    }

    [Fact]
    public void Start_up_burst_keeps_saved_slots_and_does_not_reconnect()
    {
        var (h, file) = SavedSlotsHarness();
        string before = h.Files.Files[file];
        string creds = h.Files.Files[h.StorageKey + ".txt"];
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        b.Started();
        h.Advance(1);
        // SIMPL+ sets every input at program start.
        b.TextIn(Joins.InAppSlotBase + 1, "Netflix");
        b.TextIn(Joins.InAppSlotBase + 2, "YouTube");
        b.TextIn(Joins.InCredentials, creds.Trim());
        foreach (ushort id in new ushort[] { 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21 }) b.DigitalIn(id, false);
        h.Pump();
        Assert.Equal(before, h.Files.Files[file]);
        Assert.Equal("TV", h.View.AppSlots[1]);
        Assert.Single(h.Tcp.Connections);
        Assert.Empty(h.Peer.Named("_hidC"));
        Assert.Empty(h.Peer.Named("_mcc"));
    }

    [Fact]
    public void App_slot_after_the_window_is_applied_and_saved()
    {
        var (h, file) = SavedSlotsHarness();
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        b.Started();
        h.Advance(4.9);
        b.TextIn(Joins.InAppSlotBase + 1, "Netflix");
        h.Run();
        Assert.Equal("TV", h.View.AppSlots[1]);
        h.Advance(0.2);
        b.TextIn(Joins.InAppSlotBase + 2, ""); // blank is ignored
        b.TextIn(Joins.InAppSlotBase + 1, "Netflix");
        h.Pump();
        Assert.Equal("Netflix", h.View.AppSlots[1]);
        Assert.Contains("01=com.netflix.Netflix\tNetflix\n", h.Files.Files[file]);
    }

    [Fact]
    public void Name_matching_ignores_curly_apostrophes()
    {
        foreach (var (param, advertised) in new[] { ("Plain TV", "Plain TV"), ("Yara’s Apple TV", "Yara's Apple TV"), ("Yara's Apple TV", "Yara’s Apple TV") })
        {
            var h = new ControllerHarness(deviceName: param);
            // The credential file is named from the name's UTF-8 bytes (the harness's own key goes by characters).
            string key = string.Concat(System.Text.Encoding.UTF8.GetBytes(param).Select(c => char.IsLetterOrDigit((char)c) && c < 128 ? ((char)c).ToString() : "_"));
            h.Files.Files[key + ".txt"] = FakeAppleTvSide.Creds().Format();
            h.Start();
            h.AnswerDiscovery(MdnsAnswer(advertised));
            h.Accept();
            h.Pump();
            Assert.True(h.View.IsConnected, param);
            Assert.Single(h.Tcp.Connections);
        }
    }

    /// <summary>A Companion mDNS answer (PTR, SRV, A) for an instance called <paramref name="name"/>.</summary>
    private static byte[] MdnsAnswer(string name)
    {
        var o = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 2 };
        void Name(string full)
        {
            foreach (var label in full.Split('.'))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(label);
                o.Add((byte)bytes.Length);
                o.AddRange(bytes);
            }
            o.Add(0);
        }
        void Rec(string rname, ushort type, Action rdata)
        {
            Name(rname);
            o.AddRange(new byte[] { (byte)(type >> 8), (byte)type, 0, 1, 0, 0, 0x11, 0x94 });
            int lenAt = o.Count;
            o.AddRange(new byte[] { 0, 0 });
            rdata();
            int len = o.Count - lenAt - 2;
            o[lenAt] = (byte)(len >> 8);
            o[lenAt + 1] = (byte)len;
        }
        string service = "_companion-link._tcp.local";
        Rec(service, 12, () => Name(name + "." + service));
        Rec(name + "." + service, 33, () =>
        {
            o.AddRange(new byte[] { 0, 0, 0, 0, (byte)(ControllerHarness.AtvPort >> 8), unchecked((byte)ControllerHarness.AtvPort) });
            Name("atv.local");
        });
        Rec("atv.local", 1, () => o.AddRange(new byte[] { 10, 0, 5, 118 }));
        return o.ToArray();
    }
}
