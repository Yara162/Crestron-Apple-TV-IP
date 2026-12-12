using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Controller;

/// <summary>Remote, media, keyboard and apps on a connected controller (test_controller.lua and E2E scenario 1).</summary>
public class ControllerCommandTests
{
    private static readonly byte[] SessionId = Enumerable.Repeat((byte)7, 16).ToArray();

    private static ControllerHarness ConnectedController() => ControllerHarness.Connected(pair: true);

    private static OpackDict Content(OpackDict m) => (OpackDict)m["_c"];

    private static List<OpackDict> Mcc(ControllerHarness h) => h.Peer.Named("_mcc");

    private static long Code(OpackDict m) => Opack.Int(Content(m)["_mcc"]);

    private static OpackDict Apps(params (string Id, string Name)[] apps)
    {
        var d = new OpackDict();
        foreach (var (id, name) in apps) d[id] = name;
        return d;
    }

    private static void SetApps(ControllerHarness h, params (string Id, string Name)[] apps) =>
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ => Apps(apps);

    internal static byte[] Archive(string text)
    {
        BplistDict D(params (string, object)[] kv)
        {
            var d = new BplistDict();
            foreach (var (k, v) in kv) d.Add(new KeyValuePair<string, object>(k, v));
            return d;
        }
        var objects = new BplistArray();
        objects.AddRange(new object[]
        {
            "$null", SessionId,
            D(("docSt", new BplistUid(3))),
            D(("contextBeforeInput", new BplistUid(4))), text,
        });
        return Bplist.Encode(D(
            ("$version", 100000L), ("$archiver", "RTIKeyedArchiver"),
            ("$top", D(("sessionUUID", new BplistUid(1)), ("documentState", new BplistUid(2)))),
            ("$objects", objects)));
    }

    /// <summary>The Apple TV's text field: answers _tiStart with the text its _tiC events built so far.</summary>
    internal static Func<string> Field(ControllerHarness h, bool focused = true)
    {
        string Text()
        {
            string text = "";
            foreach (var m in h.Peer.Named("_tiC"))
            {
                var a = Bplist.Decode((byte[])Content(m)["_tiD"]);
                if (Bplist.ArchiveGet(a, "textOperations", "textToAssert") != null) text = "";
                if (Bplist.ArchiveGet(a, "textOperations", "keyboardOutput", "insertionText") is string ins) text += ins;
            }
            return text;
        }
        h.Peer.Responders["_tiStart"] = _ =>
        {
            var c = new OpackDict();
            if (focused) c["_tiD"] = Archive(Text());
            return c;
        };
        return Text;
    }

    private static void Settle(ControllerHarness h) => h.Pump();

    private static void Send(ControllerHarness h, string name, OpackDict content)
    {
        h.Connection.Deliver(h.Peer.EventFrame(name, content));
        h.Run();
    }

    // ---------------------------------------------------------------- not connected

    [Fact]
    public void Commands_are_ignored_while_not_connected()
    {
        var h = new ControllerHarness();
        h.Controller.LaunchApp(1);
        h.Controller.Key(RemoteKey.VolumeUp, true);
        h.Controller.Next();
        h.Controller.Previous();
        h.Controller.SkipForward();
        h.Controller.FastForward(true);
        h.Controller.KeyboardAppend("a");
        h.Run();
        Assert.True(h.Log.Has("app 1 ignored: not connected"));
        Assert.True(h.Log.Has("VolumeUp ignored: not connected"));
        Assert.True(h.Log.Has("Next ignored: not connected"));
        Assert.True(h.Log.Has("Previous ignored: not connected"));
        Assert.True(h.Log.Has("SkipForward ignored: not connected"));
        Assert.True(h.Log.Has("FastForward ignored: not connected"));
        Assert.True(h.Log.Has("keyboard ignored: not connected"));
        Assert.Empty(h.Tcp.Connections);
    }

    // ---------------------------------------------------------------- remote and media

    [Fact]
    public void Remote_keys_reach_the_Apple_TV_as_hidC_press_and_release()
    {
        var h = ConnectedController();
        h.Controller.Key(RemoteKey.Up, true);
        h.Controller.Key(RemoteKey.Up, false);
        h.Controller.Key(RemoteKey.Select, true);
        h.Controller.Key(RemoteKey.Select, false);
        h.Controller.Key(RemoteKey.VolumeUp, true);
        h.Controller.Key(RemoteKey.VolumeUp, false);
        Settle(h);
        var hid = h.Peer.Named("_hidC").Select(m => (Opack.Int(Content(m)["_hidC"]), Opack.Int(Content(m)["_hBtS"]))).ToList();
        Assert.Equal(new[] { (1L, 1L), (1L, 2L), (6L, 1L), (6L, 2L), (8L, 1L), (8L, 2L) }, hid);
    }

    [Fact]
    public void Track_skip_and_hold_commands_send_mcc()
    {
        var h = ConnectedController();
        h.Controller.Next();
        h.Controller.Previous();
        h.Controller.SkipForward();
        h.Controller.SkipBack();
        h.Controller.FastForward(true);
        h.Controller.FastForward(false);
        h.Controller.Rewind(true);
        h.Controller.Rewind(false);
        Settle(h);
        var mcc = Mcc(h);
        Assert.Equal(new long[] { 3, 4, 7, 7, 8, 9, 10, 11 }, mcc.Select(Code).ToArray());
        Assert.Equal(10.0, Content(mcc[2])["_skpS"]);
        Assert.Equal(-10.0, Content(mcc[3])["_skpS"]);
        Assert.Null(Content(mcc[0])["_skpS"]);
    }

    [Fact]
    public void A_failed_mcc_is_logged()
    {
        var h = ConnectedController();
        h.Peer.Responders["_mcc"] = _ => null;
        h.Controller.Next();
        Settle(h);
        var req = Mcc(h).Single();
        h.Connection.Deliver(h.Peer.ReplyFrame(req, new OpackDict(), "nope"));
        h.Run();
        Assert.True(h.Log.Has("Next failed: nope"));
        Assert.True(h.View.IsConnected);
    }

    [Fact]
    public void iMC_event_lights_the_available_controls_and_disconnect_clears_them()
    {
        var h = ConnectedController();
        var c = new OpackDict();
        c["_mcF"] = 1807L;
        Send(h, "_iMC", c);
        var flags = h.View.AvailabilityShown;
        // 1807 = 0x70F: the bits are Play, Pause, Next, Previous, Volume, SkipForward and SkipBackward
        // (the brief's wording said FastForward/Rewind on and skip off; the flag arithmetic and the Lua
        // E2E, which expects AvailRewind off, say the opposite).
        foreach (var f in new[] { MediaFlags.Play, MediaFlags.Pause, MediaFlags.Next, MediaFlags.Previous,
                     MediaFlags.Volume, MediaFlags.SkipForward, MediaFlags.SkipBackward })
            Assert.True(flags.HasFlag(f), f.ToString());
        Assert.False(flags.HasFlag(MediaFlags.FastForward));
        Assert.False(flags.HasFlag(MediaFlags.Rewind));
        Assert.Equal((MediaFlags)1807, flags);

        h.Connection.Drop("lost");
        h.Run();
        Assert.Equal(MediaFlags.None, h.View.AvailabilityShown);
    }

    [Fact]
    public void iMC_without_an_integer_flags_field_is_ignored()
    {
        var h = ConnectedController();
        var c = new OpackDict();
        c["_mcF"] = "x";
        Send(h, "_iMC", c);
        Assert.Equal(MediaFlags.None, h.View.AvailabilityShown);
        Assert.True(h.View.IsConnected);
    }

    // ---------------------------------------------------------------- keyboard

    [Fact]
    public void With_no_text_field_a_key_does_nothing()
    {
        var h = ConnectedController();
        h.Controller.KeyboardAppend("A");
        Settle(h);
        Assert.Empty(h.Peer.Named("_tiC"));
        Assert.False(h.View.KeyboardActive);
        Assert.True(h.Log.Has("keyboard: no text field"));
    }

    [Fact]
    public void With_a_field_append_backspace_and_set_edit_the_text()
    {
        var h = ConnectedController();
        var text = Field(h);
        h.Controller.KeyboardAppend("A");
        Settle(h);
        h.Controller.KeyboardAppend("b");
        Settle(h);
        Assert.Equal("Ab", text());
        Assert.Equal("Ab", h.View.KeyboardText);
        Assert.True(h.View.KeyboardActive);
        h.Controller.KeyboardBackspace();
        Settle(h);
        Assert.Equal("A", text());
        h.Controller.KeyboardSet("café");
        Settle(h);
        Assert.Equal("café", text());
        Assert.Equal("café", h.View.KeyboardText);
        h.Controller.KeyboardClear();
        Settle(h);
        Assert.Equal("", text());
    }

    [Fact]
    public void Queued_appends_are_merged_into_one_operation()
    {
        var h = ConnectedController();
        var text = Field(h);
        h.Controller.KeyboardAppend("a");
        h.Controller.KeyboardAppend("b");
        h.Controller.KeyboardAppend("c");
        h.Run(); // all three are queued before the first reply
        Settle(h);
        Assert.Equal("abc", text());
        Assert.Equal(1 + 2, h.Peer.Named("_tiStart").Count); // the startup one, then "a" and "bc"
        Assert.Equal(2, h.Peer.Named("_tiC").Count);
    }

    [Fact]
    public void tiStarted_and_tiStopped_events_drive_the_keyboard_output()
    {
        var h = ConnectedController();
        var c = new OpackDict();
        c["_tiD"] = Archive("hi");
        Send(h, "_tiStarted", c);
        Assert.True(h.View.KeyboardActive);
        Assert.Equal("hi", h.View.KeyboardText);
        Send(h, "_tiStopped", new OpackDict());
        Assert.False(h.View.KeyboardActive);

        Send(h, "_tiStarted", new OpackDict());
        Assert.True(h.View.KeyboardActive);
        Assert.Equal("", h.View.KeyboardText);

        h.Connection.Drop("lost");
        h.Run();
        Assert.False(h.View.KeyboardActive);
    }

    // ---------------------------------------------------------------- apps

    private static readonly (string, string)[] ThreeApps =
    {
        ("com.apple.TVWatchList", "TV"), ("com.google.ios.youtube", "YouTube"), ("com.plexapp.plex", "Plex"),
        ("com.apple.Settings", "Settings"),
    };

    [Fact]
    public void Connecting_fetches_the_app_list_pre_fills_saves_and_shows_the_slots()
    {
        var h = new ControllerHarness(savedCredentials: AppleTvIp.Core.Tests.Companion.FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ => Apps(("com.plexapp.plex", "Plex"), ("com.apple.TVWatchList", "TV"), ("com.google.ios.youtube", "YouTube"));
        h.Pump();
        Assert.Equal("TV", h.View.AppSlots[1]);
        Assert.Equal("YouTube", h.View.AppSlots[2]);
        Assert.Equal("Plex", h.View.AppSlots[3]);
        Assert.Equal("", h.View.AppSlots[4]);
        Assert.Equal(new[] { "TV", "YouTube", "Plex" }, h.View.InstalledAppsShown);
        string file = h.Files.Files[h.StorageKey + "-apps.txt"];
        Assert.Equal("01=com.apple.TVWatchList\tTV\n02=com.google.ios.youtube\tYouTube\n03=com.plexapp.plex\tPlex\n", file);
    }

    [Fact]
    public void App_count_reports_every_installed_app_beyond_the_slot_count()
    {
        var h = new ControllerHarness(savedCredentials: AppleTvIp.Core.Tests.Companion.FakeAppleTvSide.Creds().Format(), appSlots: 50);
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ =>
            Apps(Enumerable.Range(1, 106).Select(i => ("com.example.app" + i, "App " + i)).ToArray());
        h.Pump();
        Assert.Equal(106, h.View.AppCountShown);
        Assert.Equal(50, h.View.InstalledAppsShown.Count);
    }

    [Fact]
    public void Undefined_media_flag_bits_are_masked()
    {
        var h = ConnectedController();
        var c = new OpackDict();
        c["_mcF"] = 463L; // 0x1CF: 0x40 and 0x80 are not defined
        Send(h, "_iMC", c);
        Assert.Equal((MediaFlags)(463 & ~0xC0), h.View.AvailabilityShown);
    }

    [Fact]
    public void Saved_slots_show_their_names_at_Start_before_the_list_arrives()
    {
        var h = new ControllerHarness(savedCredentials: AppleTvIp.Core.Tests.Companion.FakeAppleTvSide.Creds().Format());
        h.Files.Files[h.StorageKey + "-apps.txt"] = "02=com.plexapp.plex\tPlex\n";
        h.Controller.Start();
        h.Run();
        Assert.Equal("Plex", h.View.AppSlots[2]);
        Assert.Equal("", h.View.AppSlots[1]);
    }

    [Fact]
    public void App_button_opens_the_slots_bundle_id_and_assign_changes_the_slot()
    {
        var h = new ControllerHarness(savedCredentials: AppleTvIp.Core.Tests.Companion.FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        SetApps(h, ThreeApps);
        h.Pump();
        h.Controller.LaunchApp(1);
        Settle(h);
        var launch = h.Peer.Named("_launchApp").Single();
        Assert.Equal("com.apple.TVWatchList", Content(launch)["_bundleID"]);

        h.Controller.AssignAppSlot(3, "Settings");
        Settle(h);
        Assert.Equal("Settings", h.View.AppSlots[3]);
        Assert.Contains("03=com.apple.Settings\tSettings\n", h.Files.Files[h.StorageKey + "-apps.txt"]);
        h.Controller.LaunchApp(3);
        Settle(h);
        Assert.Equal("com.apple.Settings", Content(h.Peer.Named("_launchApp").Last())["_bundleID"]);
    }

    [Fact]
    public void An_empty_or_uninstalled_slot_is_not_launched_and_unknown_text_changes_nothing()
    {
        var h = new ControllerHarness(savedCredentials: AppleTvIp.Core.Tests.Companion.FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        SetApps(h, ("com.apple.TVWatchList", "TV"));
        h.Pump();
        string before = h.Files.Files[h.StorageKey + "-apps.txt"];
        h.Controller.LaunchApp(5);
        h.Controller.AssignAppSlot(2, "No such app");
        h.Controller.AssignAppSlot(2, "");
        Settle(h);
        Assert.True(h.Log.Has("app 5: no installed app in this slot"));
        Assert.Empty(h.Peer.Named("_launchApp"));
        Assert.Equal(before, h.Files.Files[h.StorageKey + "-apps.txt"]);
        Assert.Equal("", h.View.AppSlots[2]);
    }

    [Fact]
    public void RefreshApps_asks_again()
    {
        var h = ConnectedController();
        int before = h.Peer.Named("FetchLaunchableApplicationsEvent").Count;
        SetApps(h, ("com.google.ios.youtube", "YouTube"));
        h.Controller.RefreshApps();
        Settle(h);
        Assert.Equal(before + 1, h.Peer.Named("FetchLaunchableApplicationsEvent").Count);
        Assert.Equal("YouTube", h.View.AppSlots[1]);
    }

    [Fact]
    public void A_failed_app_list_is_logged_and_the_connection_stays_up()
    {
        var h = ConnectedController();
        h.Peer.Responders["FetchLaunchableApplicationsEvent"] = _ => null;
        h.Controller.RefreshApps();
        Settle(h);
        h.Connection.Deliver(h.Peer.ReplyFrame(h.Peer.Named("FetchLaunchableApplicationsEvent").Last(), new OpackDict(), "unsupported"));
        h.Run();
        Assert.True(h.Log.Has("app list failed: unsupported"));
        Assert.True(h.View.IsConnected);
    }
}
