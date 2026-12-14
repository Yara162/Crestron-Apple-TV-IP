using AppleTvIp.Core.Util;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.AirPlay;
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

    private sealed class CountingSink : IJoinSink
    {
        public List<(char Kind, ushort Id, string Value)> Sent { get; } = new();
        public void Digital(ushort id, bool value) => Sent.Add(('D', id, value ? "1" : "0"));
        public void Analog(ushort id, ushort value) => Sent.Add(('A', id, value.ToString()));
        public void Text(ushort id, string value) => Sent.Add(('S', id, value));
        public int Count(char kind, ushort id) => Sent.Count(x => x.Kind == kind && x.Id == id);
    }

    // Found on the RMC4: every second's position update re-sent NP_Title$, NP_Artist$ and
    // NP_State$ unchanged, and in SIMPL each one is a change event for whatever hangs off it.
    [Fact]
    public void An_output_is_sent_only_when_its_value_changes()
    {
        var sink = new CountingSink();
        var b = new ModuleBridge(sink, new ManualScheduler());

        b.NowPlaying(new NowPlayingView { Title = "Severance", State = "Playing", Playing = true, Position = 10, PositionText = "0:10" });
        b.NowPlaying(new NowPlayingView { Title = "Severance", State = "Playing", Playing = true, Position = 11, PositionText = "0:11" });
        b.Status(StatusCode.Ok, "Connected");
        b.Status(StatusCode.Ok, "Connected");
        b.Connected(true);
        b.Connected(true);

        Assert.Equal(1, sink.Count('S', Joins.NpTitle));
        Assert.Equal(1, sink.Count('S', Joins.NpState));
        Assert.Equal(1, sink.Count('D', Joins.NpPlaying));
        Assert.Equal(2, sink.Count('S', Joins.NpPositionText));
        Assert.Equal(2, sink.Count('A', Joins.NpPosition));
        Assert.Equal(1, sink.Count('S', Joins.Status));
        Assert.Equal(1, sink.Count('A', Joins.StatusCode));
        Assert.Equal(1, sink.Count('D', Joins.Connected));

        // A real change still goes out, and going back to an earlier value is a change too.
        b.NowPlaying(new NowPlayingView { Title = "Other", State = "Playing", Playing = true, Position = 11, PositionText = "0:11" });
        b.NowPlaying(new NowPlayingView { Title = "Severance", State = "Playing", Playing = true, Position = 11, PositionText = "0:11" });
        Assert.Equal(3, sink.Count('S', Joins.NpTitle));
        Assert.Equal(new[] { "Severance", "Other", "Severance" },
            sink.Sent.Where(x => x.Kind == 'S' && x.Id == Joins.NpTitle).Select(x => x.Value));
    }

    [Fact]
    public void The_first_value_of_every_output_is_sent_even_when_empty_or_zero()
    {
        var sink = new CountingSink();
        var b = new ModuleBridge(sink, new ManualScheduler());

        b.NowPlaying(new NowPlayingView());
        b.Connected(false);
        b.Credentials("");

        Assert.Equal(1, sink.Count('S', Joins.NpTitle));
        Assert.Equal(1, sink.Count('A', Joins.NpPosition));
        Assert.Equal(1, sink.Count('D', Joins.Connected));
        Assert.Equal(1, sink.Count('S', Joins.CredentialsOut));
    }

    // A real pairing: UUID pairing ids make the pyatv string 275 characters.
    private static readonly string RealCreds =
        string.Concat(Enumerable.Repeat("ab", 32)) + ":" + string.Concat(Enumerable.Repeat("cd", 32)) + ":" +
        Hex.Encode(System.Text.Encoding.ASCII.GetBytes("5D797FD3-3538-427E-A47B-A32FC6CF3A6A")) + ":" +
        Hex.Encode(System.Text.Encoding.ASCII.GetBytes("0a0b0c0d-1111-2222-3333-444455556666"));

    [Fact]
    public void Credential_outputs_carry_a_compact_pairing_that_fits_and_parses_back()
    {
        var (b, s) = Outputs();
        Assert.True(RealCreds.Length > 255);

        b.Credentials(RealCreds);
        b.AirPlayCredentials(RealCreds);

        foreach (ushort id in new[] { Joins.CredentialsOut, Joins.AirPlayCredentialsOut })
        {
            string shown = s.T[id];
            Assert.True(shown.Length <= 255, "output is " + shown.Length + " chars");
            Assert.DoesNotContain("...", shown);
            Assert.Equal(RealCreds, Credentials.Parse(shown).Format());
        }
    }

    [Fact]
    public void Unparsable_credential_text_is_echoed_whole_or_blank_never_cut()
    {
        var (b, s) = Outputs();

        b.Credentials("not a pairing…");
        Assert.Equal("not a pairing...", s.T[Joins.CredentialsOut]);

        b.Credentials(new string('x', 300));
        Assert.Equal("", s.T[Joins.CredentialsOut]);
    }

    [Fact]
    public void Credential_outputs_are_blank_when_unpaired()
    {
        var (b, s) = Outputs();

        b.Credentials("");
        b.AirPlayCredentials("");

        Assert.Equal("", s.T[Joins.CredentialsOut]);
        Assert.Equal("", s.T[Joins.AirPlayCredentialsOut]);
    }

    [Fact]
    public void Pasting_the_compact_output_back_is_the_pairing_in_use()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Pump();
        Assert.True(h.View.IsConnected);
        var sink = new Sink();
        var bridge = new ModuleBridge(sink, h.Scheduler) { Controller = h.Controller };
        bridge.Credentials(h.View.CredentialsShown); // what the module shows for the pairing in use
        string compact = sink.T[Joins.CredentialsOut];
        Assert.StartsWith("atv1:", compact);
        h.Files.Files.Clear();

        bridge.TextIn(Joins.InCredentials, compact);
        h.Run();
        h.Advance(5);

        Assert.True(h.View.IsConnected);
        Assert.Single(h.Tcp.Connections);
        Assert.Empty(h.Files.Files); // not saved again: the controller saw the same pairing
    }

    [Fact]
    public void Pasting_the_compact_airplay_output_back_is_the_pairing_in_use()
    {
        var h = ControllerHarness.Connected(nowPlaying: true, airPlayCredentials: ControllerHarness.ValidCreds);
        var sink = new Sink();
        var bridge = new ModuleBridge(sink, h.Scheduler) { Controller = h.Controller };
        bridge.AirPlayCredentials(h.View.AirPlayCredentialsShown);
        string compact = sink.T[Joins.AirPlayCredentialsOut];
        Assert.StartsWith("atv1:", compact);
        int sessions = h.AirPlaySessions.Count;
        h.Files.Files.Clear();

        bridge.TextIn(Joins.InAirPlayCredentials, compact);
        h.Run();
        h.Advance(5);

        Assert.Empty(h.Files.Files);
        Assert.Equal(sessions, h.AirPlaySessions.Count);
    }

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
    public void Keyboard_inputs_each_do_their_own_operation_and_blanks_are_ignored()
    {
        var (h, b) = ConnectedBridge();
        var text = ControllerCommandTests.Field(h);
        b.TextIn(Joins.InKeyboardAppend, ""); // ignored
        b.TextIn(Joins.InPin, "  "); // ignored
        b.TextIn(Joins.InCredentials, ""); // ignored
        b.TextIn(Joins.InAirPlayCredentials, ""); // ignored
        h.Pump();
        Assert.Empty(h.Peer.Named("_tiC"));

        b.TextIn(Joins.InKeyboardSet, "ab");
        h.Pump();
        Assert.Equal("ab", text());
        b.TextIn(Joins.InKeyboardAppend, "c");
        h.Pump();
        Assert.Equal("abc", text());
        b.DigitalIn(Joins.InKeyboardBackspace, true);
        b.DigitalIn(Joins.InKeyboardBackspace, false); // the fall does nothing
        h.Pump();
        Assert.Equal("ab", text());
        b.DigitalIn(Joins.InKeyboardClear, true);
        h.Pump();
        Assert.Equal("", text());
        Assert.Single(h.Tcp.Connections);
    }

    private static NowPlaying Track(ControllerHarness h) => new()
    {
        App = "Music", Bundle = "com.apple.TVMusic", Title = "T", State = Mrp.State.Playing, Duration = 120, Elapsed = 10,
        Timestamp = h.UnixNow - Mrp.CocoaEpoch, Rate = 1.0, RepeatMode = Mrp.Repeat.All, ShuffleMode = Mrp.Shuffle.Off,
        CanToggle = true, CanNext = true, CanPrevious = true, CanSeek = true, CanRepeat = true, CanShuffle = true,
    };

    private static (int Cmd, ProtoFields Options) Mrp1(byte[] raw)
    {
        var f = Protobuf.Decode(raw);
        var inner = Protobuf.Msg(f, 6);
        return ((int)Protobuf.Int(inner, 1).Value, Protobuf.Msg(inner, 2));
    }

    private static (ControllerHarness H, ModuleBridge B) NowPlayingBridge()
    {
        var h = ControllerHarness.Connected(nowPlaying: true, airPlayCredentials: ControllerHarness.ValidCreds);
        h.AirPlay.Ready();
        h.AirPlay.Show(Track(h));
        h.Run();
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        b.Started();
        return (h, b);
    }

    [Fact]
    public void Now_playing_digitals_each_send_their_own_mrp_command()
    {
        var (h, b) = NowPlayingBridge();
        var ap = h.AirPlay;
        void Press(ushort id) { b.DigitalIn(id, true); b.DigitalIn(id, false); h.Run(); }
        ap.Sent.Clear();
        Press(Joins.InNpPlayPause);
        Press(Joins.InNpPrevious);
        Press(Joins.InNpNext);
        Press(Joins.InNpRepeat);
        Press(Joins.InNpShuffle);
        var sent = ap.Sent.Select(Mrp1).ToList();
        Assert.Equal(new[] { Mrp.Cmd.Toggle, Mrp.Cmd.Previous, Mrp.Cmd.Next, Mrp.Cmd.ChangeRepeat, Mrp.Cmd.ChangeShuffle }, sent.Select(x => x.Cmd).ToArray());
        Assert.Equal(Mrp.Repeat.One, Protobuf.Int(sent[3].Options, 10)); // All -> One
        Assert.Equal(Mrp.Shuffle.Songs, Protobuf.Int(sent[4].Options, 11)); // Off -> Songs
    }

    [Fact]
    public void Seek_inputs_map_seconds_and_progress_separately()
    {
        var (h, b) = NowPlayingBridge();
        var ap = h.AirPlay;
        ap.Sent.Clear();
        b.AnalogIn(Joins.InNpSeek, 30);
        b.AnalogIn(Joins.InNpSeekProgress, 32768);
        h.Run();
        var seconds = ap.Sent.Select(r => { var (c, o) = Mrp1(r); Assert.Equal(Mrp.Cmd.Seek, c); return Protobuf.Double(o, 9).Value; }).ToList();
        Assert.Equal(2, seconds.Count);
        Assert.Equal(30.0, seconds[0], 9);
        Assert.Equal(32768 / 65535.0 * 120, seconds[1], 9);
    }

    [Fact]
    public void Pair_and_Unpair_inputs_reach_the_controller()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        h.Start();
        b.DigitalIn(Joins.InPair, false); // a fall alone does nothing
        h.Run();
        Assert.NotEqual("Pairing… starting", h.View.StatusText);
        b.DigitalIn(Joins.InPair, true);
        h.Run();
        h.AnswerDiscovery();
        Assert.Equal("Pairing… starting", h.View.StatusText);
        b.DigitalIn(Joins.InUnpair, true);
        h.Run();
        Assert.Equal("", h.View.CredentialsShown);
        Assert.Equal("Not paired", h.View.StatusText);
        Assert.False(h.Files.Files.ContainsKey(h.StorageKey + ".txt"));
    }

    [Fact]
    public void Refresh_apps_input_fetches_the_app_list_again()
    {
        var (h, b) = ConnectedBridge();
        int before = h.Peer.Named("FetchLaunchableApplicationsEvent").Count;
        b.DigitalIn(Joins.InRefreshApps, true);
        b.DigitalIn(Joins.InRefreshApps, false);
        h.Pump();
        Assert.Equal(before + 1, h.Peer.Named("FetchLaunchableApplicationsEvent").Count);
    }

    [Fact]
    public void A_second_Started_restarts_the_window_and_the_first_timer_does_not_unlock_early()
    {
        var (h, file) = SavedSlotsHarness();
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        b.Started();
        h.Advance(3);
        b.Started();
        h.Advance(2.5); // 5.5 s after the first, 2.5 s after the second
        b.TextIn(Joins.InAppSlotBase + 1, "Netflix");
        h.Pump();
        Assert.Equal("TV", h.View.AppSlots[1]);
        h.Advance(2.6); // 8.1 s after the first, 5.1 s after the second
        b.TextIn(Joins.InAppSlotBase + 1, "Netflix");
        h.Pump();
        Assert.Equal("Netflix", h.View.AppSlots[1]);
    }

    [Fact]
    public void A_release_without_a_press_the_bridge_acted_on_is_not_sent()
    {
        var h = ControllerHarness.Connected();
        var b = new ModuleBridge(new Sink(), h.Scheduler);
        b.DigitalIn(Joins.InKeyUp, true); // no controller yet: dropped, not remembered
        b.Controller = h.Controller;
        b.DigitalIn(Joins.InKeyUp, false);
        h.Pump();
        Assert.Empty(h.Peer.Named("_hidC"));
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

    /// <summary>The Apple TV on the LAN: answers discovery, accepts each new connection and every handshake step at once.</summary>
    private static void AnswerLikeAnAppleTv(ControllerHarness h, HashSet<FakeTcpConnection> accepted)
    {
        h.Run();
        h.AnswerDiscovery(); // ignored unless the controller is discovering
        foreach (var c in h.Tcp.Connections.Where(c => accepted.Add(c)).ToList()) c.Connected();
        h.Pump();
    }

    /// <summary>
    /// The .usp's Main: Initialize (the bridge's start-up window, then the controller's Start), then at
    /// once the wired Credentials$ and AirPlay_Credentials$; then 1.1 s with an Apple TV that answers.
    /// </summary>
    private static void UspStartWithWiredPairing(ControllerHarness h, string credentials, string airPlayCredentials = null)
    {
        var b = new ModuleBridge(new Sink(), h.Scheduler) { Controller = h.Controller };
        var accepted = new HashSet<FakeTcpConnection>();
        b.Started();
        h.Controller.Start();
        b.TextIn(Joins.InCredentials, credentials);
        if (airPlayCredentials != null) b.TextIn(Joins.InAirPlayCredentials, airPlayCredentials);
        AnswerLikeAnAppleTv(h, accepted);
        h.Advance(0.5); // the start-up connect
        AnswerLikeAnAppleTv(h, accepted);
        h.Advance(0.6);
        AnswerLikeAnAppleTv(h, accepted);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Wired_saved_pairing_re_sent_at_start_neither_rewrites_the_file_nor_reconnects(bool compact, bool savedNonCanonical)
    {
        var creds = FakeAppleTvSide.Creds();
        // A file copied in by hand may hold upper-case hex and a line break: the same pairing.
        string saved = savedNonCanonical ? creds.Format().ToUpperInvariant() + "\n" : creds.Format();
        var h = new ControllerHarness(savedCredentials: saved);

        UspStartWithWiredPairing(h, compact ? creds.FormatCompact() : creds.Format());

        Assert.Equal("Connected", h.View.StatusText);
        Assert.Single(h.Tcp.Connections);
        Assert.False(h.Connection.Closed);
        Assert.DoesNotContain(h.StorageKey + ".txt", h.Files.Writes);
        Assert.Equal(saved, h.Files.Files[h.StorageKey + ".txt"]);
    }

    [Fact]
    public void Wired_new_pairing_at_start_is_saved_and_connects_once()
    {
        var creds = FakeAppleTvSide.Creds();
        var h = new ControllerHarness(); // nothing saved yet

        UspStartWithWiredPairing(h, creds.FormatCompact());

        Assert.Equal("Connected", h.View.StatusText);
        Assert.Single(h.Tcp.Connections);
        Assert.False(h.Connection.Closed);
        Assert.Equal(new[] { h.StorageKey + ".txt" }, h.Files.Writes);
        Assert.Equal(creds.Format(), h.Files.Files[h.StorageKey + ".txt"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Wired_saved_AirPlay_pairing_re_sent_at_start_is_not_saved_again(bool compact, bool savedNonCanonical)
    {
        var creds = FakeAppleTvSide.Creds();
        var airPlay = Credentials.Parse(RealCreds);
        string saved = savedNonCanonical ? airPlay.Format().ToUpperInvariant() + "\n" : airPlay.Format();
        var h = new ControllerHarness(savedCredentials: creds.Format(), nowPlaying: true, savedAirPlayCredentials: saved);

        UspStartWithWiredPairing(h, creds.FormatCompact(), compact ? airPlay.FormatCompact() : airPlay.Format());

        Assert.Equal("Connected", h.View.StatusText);
        Assert.Single(h.Tcp.Connections);
        Assert.DoesNotContain(h.StorageKey + ".txt", h.Files.Writes);
        Assert.DoesNotContain(h.StorageKey + "-airplay.txt", h.Files.Writes);
        Assert.Equal(saved, h.Files.Files[h.StorageKey + "-airplay.txt"]);
        Assert.Single(h.AirPlaySessions); // started once, when the remote connection was ready
        Assert.Equal(airPlay.Format(), h.AirPlay.ConnectedWith.Format());
        Assert.Equal(new[] { "Connect" }, h.AirPlay.Calls);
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
