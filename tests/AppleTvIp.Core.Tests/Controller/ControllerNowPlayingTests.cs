using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Tests.Companion;
using AppleTvIp.Core.Tests.Fakes;
using static AppleTvIp.Core.Tests.Controller.ControllerHarness;

namespace AppleTvIp.Core.Tests.Controller;

/// <summary>
/// The Now Playing side of the controller (ports src/plugin/nowplaying.lua and the Now Playing
/// parts of src/plugin/controller.lua): two-step pairing, the AirPlay session beside Companion,
/// the Now Playing outputs and inputs. The AirPlay session is a <see cref="FakeAirPlaySession"/>.
/// </summary>
public class ControllerNowPlayingTests
{
    /// <summary>AirPlay credentials (any valid pyatv string: the session is a double).</summary>
    private static readonly string AirPlayCreds = ValidCreds;

    private const string AirPlayFile = "Living_Room-airplay.txt";

    // ---------------------------------------------------------------- helpers

    /// <summary>Connected, with AirPlay credentials saved and the AirPlay session ready.</summary>
    private static ControllerHarness NowPlayingReady()
    {
        var h = Connected(nowPlaying: true, airPlayCredentials: AirPlayCreds);
        var ap = h.AirPlay;
        Assert.NotNull(ap);
        Assert.Equal(new[] { "Connect" }, ap.Calls);
        Assert.Equal("Connecting…", h.View.NowPlayingStatusText);
        ap.Ready();
        h.Run();
        Assert.Equal("Connected", h.View.NowPlayingStatusText);
        Assert.True(h.View.NowPlayingConnectedShown);
        return h;
    }

    /// <summary>Pair pressed with Now Playing on, PIN 1 typed: step 2 has started.</summary>
    private static ControllerHarness PairedStepOne(string savedCredentials = null, string airPlayCredentials = null)
    {
        var h = new ControllerHarness(savedCredentials: savedCredentials, nowPlaying: true, savedAirPlayCredentials: airPlayCredentials);
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter PIN 1 of 2 shown on the TV", h.View.StatusText);
        Assert.True(h.View.PinNeededShown);
        h.Controller.SubmitPin(h.Pin);
        h.Pump();
        Assert.True(h.Peer.Side.PinAccepted);
        Assert.Equal("Pairing… starting step 2 of 2", h.View.StatusText);
        Assert.Equal(StatusCode.Initializing, h.View.StatusCode);
        Assert.False(h.View.PinNeededShown);
        Assert.Single(h.AirPlaySessions);
        Assert.Equal(new[] { "Pair" }, h.AirPlay.Calls);
        return h;
    }

    /// <summary>Step 2 shows PIN 2 and it is typed.</summary>
    private static FakeAirPlaySession TypePinTwo(ControllerHarness h, string pin = "5678")
    {
        var ap = h.AirPlay;
        ap.ShowPin();
        h.Run();
        Assert.Equal("Pairing… enter PIN 2 of 2 shown on the TV", h.View.StatusText);
        Assert.True(h.View.PinNeededShown);
        h.Controller.SubmitPin(" " + pin + " ");
        h.Run();
        Assert.Equal(pin, ap.PinGiven);
        Assert.Equal("Pairing… working, step 2 of 2 (about 5 s)", h.View.StatusText);
        Assert.False(h.View.PinNeededShown);
        return ap;
    }

    /// <summary>The Apple Music track of tests/vectors/mrp_capture.json, playing, repeat All.</summary>
    private static NowPlaying MusicTrack(ControllerHarness h, int state = Mrp.State.Playing, double elapsed = 61.5,
        bool canSeek = true, int? repeat = Mrp.Repeat.All, int? shuffle = Mrp.Shuffle.Off) => new()
    {
        App = "Music",
        Bundle = "com.apple.TVMusic",
        Title = "Acid Pogo",
        Artist = "Steve Aoki & Reinier Zonneveld",
        Album = "Acid Pogo (feat. Sofiloud) - Single",
        Genre = "Techno",
        State = state,
        Duration = 122.32394557823129,
        Elapsed = elapsed,
        Timestamp = h.UnixNow - Mrp.CocoaEpoch,
        Rate = state == Mrp.State.Playing ? 1.0 : 0.0,
        RepeatMode = repeat,
        ShuffleMode = shuffle,
        CanToggle = true,
        CanNext = true,
        CanPrevious = true,
        CanSeek = canSeek,
        CanRepeat = true,
        CanShuffle = true,
    };

    /// <summary>An MRP SEND_COMMAND: the command and its options.</summary>
    private static (int Cmd, ProtoFields Options) Command(byte[] raw)
    {
        var f = Protobuf.Decode(raw);
        Assert.Equal(Mrp.Type.SendCommand, (int)Protobuf.Int(f, 1).Value);
        var inner = Protobuf.Msg(f, 6);
        return ((int)Protobuf.Int(inner, 1).Value, Protobuf.Msg(inner, 2));
    }

    private static double SeekSeconds(byte[] raw)
    {
        var (cmd, options) = Command(raw);
        Assert.Equal(Mrp.Cmd.Seek, cmd);
        return Protobuf.Double(options, 9).Value;
    }

    private static List<(long Key, long Down)> HidPresses(ControllerHarness h) =>
        h.Peer.Named("_hidC").Select(m => (Opack.Int(((OpackDict)m["_c"])["_hidC"]), Opack.Int(((OpackDict)m["_c"])["_hBtS"]))).ToList();

    // ---------------------------------------------------------------- pairing

    [Fact]
    public void Now_playing_off_pairs_in_one_step_as_before()
    {
        var h = new ControllerHarness();
        Assert.False(h.Options.NowPlaying);
        Assert.Equal(7000, h.Options.AirPlayPort);
        h.Start();
        h.PairAndConnect();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Empty(h.AirPlaySessions);
        Assert.DoesNotContain(h.View.StatusHistory, s => s.Contains("of 2"));
        Assert.Contains("Pairing… working (about 5 s)", h.View.StatusHistory);
        Assert.Null(h.View.NowPlayingStatusText);
        Assert.Null(h.View.AirPlayCredentialsShown);
        Assert.Equal(0, h.View.NowPlayingCalls);
        Assert.DoesNotContain(h.Files.Files.Keys, k => k.EndsWith("-airplay.txt"));
    }

    [Fact]
    public void Now_playing_on_asks_for_PIN_1_of_2_then_PIN_2_of_2()
    {
        var h = PairedStepOne();
        Assert.Contains("Pairing… working (about 5 s)", h.View.StatusHistory);
        string companion = h.Files.Files["Living_Room.txt"];
        Assert.Equal(companion, h.View.CredentialsShown);
        var pairingSocket = h.Connection;
        Assert.True(pairingSocket.Closed);

        var ap = h.AirPlay;
        Assert.Equal(AtvIp, ap.Options.Ip);
        Assert.Equal(7000, ap.Options.Port);
        Assert.Equal("Apple TV to Crestron IP Plugin", ap.Options.Name);

        TypePinTwo(h);
        var airplay = Credentials.Parse(AirPlayCreds);
        ap.Paired(airplay);
        h.Run();
        Assert.Equal(AirPlayCreds, h.Files.Files[AirPlayFile]);
        Assert.Equal(AirPlayCreds, h.View.AirPlayCredentialsShown);
        Assert.Equal(companion, h.Files.Files["Living_Room.txt"]);

        // Paired: the remote connects with step 1's credentials, then AirPlay with step 2's.
        Assert.Equal("Discovering…", h.View.StatusText);
        Assert.Single(h.AirPlaySessions);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.Peer.Verified);
        Assert.Equal(2, h.AirPlaySessions.Count);
        var session = h.AirPlay;
        Assert.Equal(new[] { "Connect" }, session.Calls);
        Assert.Equal(AirPlayCreds, session.ConnectedWith.Format());
        Assert.Equal(AtvIp, session.Options.Ip);
        Assert.Equal("Connecting…", h.View.NowPlayingStatusText);
        session.Ready();
        h.Run();
        Assert.Equal("Connected", h.View.NowPlayingStatusText);
        Assert.True(h.View.NowPlayingConnectedShown);
    }

    [Theory]
    [InlineData("Wrong PIN", false)]
    [InlineData("request timed out", true)] // AirPlayConnection's own 10 s timeout closes with retry
    public void Step_two_failure_keeps_the_remote_paired_and_connected(string reason, bool retry)
    {
        var h = PairedStepOne();
        string companion = h.Files.Files["Living_Room.txt"];
        var ap = TypePinTwo(h);
        ap.Drop(reason, retry);
        h.Run();
        Assert.Equal("Pairing failed: " + reason, h.View.NowPlayingStatusText);
        Assert.Equal("Discovering…", h.View.StatusText);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.View.IsConnected);
        Assert.True(h.Peer.Verified);
        Assert.Equal(companion, h.Files.Files["Living_Room.txt"]);
        Assert.False(h.Files.Files.ContainsKey(AirPlayFile));

        // The remote works; Now Playing still says why it is not there, and retries nothing.
        h.Controller.Key(RemoteKey.Select, true);
        h.Pump();
        Assert.Equal(new[] { (6L, 1L) }, HidPresses(h));
        Assert.Equal("Pairing failed: " + reason, h.View.NowPlayingStatusText);
        h.Advance(60);
        Assert.Single(h.AirPlaySessions);
        Assert.Equal("Pairing failed: " + reason, h.View.NowPlayingStatusText);
    }

    [Fact]
    public void Step_two_PIN_never_typed_times_out_and_the_remote_connects_with_step_ones_credentials()
    {
        var h = PairedStepOne();
        string companion = h.Files.Files["Living_Room.txt"];
        var ap = h.AirPlay;
        ap.ShowPin();
        h.Run();
        h.Advance(299.9);
        Assert.Equal("Pairing… enter PIN 2 of 2 shown on the TV", h.View.StatusText);
        Assert.False(ap.Closed);
        h.Advance(0.1);
        Assert.True(ap.Closed);
        Assert.Equal("Pairing failed: timed out", h.View.NowPlayingStatusText);
        Assert.False(h.View.PinNeededShown);
        Assert.Equal("Discovering…", h.View.StatusText); // at once: no Fault, no 30 s wait
        Assert.DoesNotContain(h.View.StatusHistory, t => t == "Pairing failed: timed out");
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.Peer.Verified);
        Assert.Equal(companion, h.Files.Files["Living_Room.txt"]);
        Assert.Equal("Pairing failed: timed out", h.View.NowPlayingStatusText);
    }

    [Fact]
    public void Step_two_without_a_PIN_prompt_within_15_s_times_out()
    {
        var h = PairedStepOne();
        var ap = h.AirPlay;
        h.Advance(14.9);
        Assert.Equal("Pairing… starting step 2 of 2", h.View.StatusText);
        h.Advance(0.1);
        Assert.True(ap.Closed);
        Assert.Equal("Pairing failed: timed out", h.View.NowPlayingStatusText);
        Assert.Equal("Discovering…", h.View.StatusText);
        Assert.DoesNotContain(h.View.StatusHistory, t => t == "Pairing failed: timed out");
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Equal("Pairing failed: timed out", h.View.NowPlayingStatusText);
    }

    [Fact]
    public void Step_two_failure_text_stays_until_airplay_is_ready_with_the_old_credentials()
    {
        var h = PairedStepOne(airPlayCredentials: AirPlayCreds);
        var ap = TypePinTwo(h);
        ap.Drop("Wrong PIN", false);
        h.Run();
        Assert.Equal("Pairing failed: Wrong PIN", h.View.NowPlayingStatusText);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        // The old AirPlay credentials are kept and tried; the failure stays readable meanwhile.
        Assert.Equal(AirPlayCreds, h.Files.Files[AirPlayFile]);
        Assert.Equal(2, h.AirPlaySessions.Count);
        var session = h.AirPlay;
        Assert.Equal(AirPlayCreds, session.ConnectedWith.Format());
        Assert.Equal("Pairing failed: Wrong PIN", h.View.NowPlayingStatusText);
        Assert.DoesNotContain("Waiting for the remote connection", h.View.NowPlayingStatusHistory.SkipWhile(t => t != "Pairing failed: Wrong PIN"));
        Assert.DoesNotContain("Connecting…", h.View.NowPlayingStatusHistory.SkipWhile(t => t != "Pairing failed: Wrong PIN"));
        session.Drop("Connection refused", true); // a retry still keeps it
        h.Run();
        Assert.Equal("Pairing failed: Wrong PIN", h.View.NowPlayingStatusText);
        h.Advance(2);
        h.AirPlay.Ready();
        h.Run();
        Assert.Equal("Connected", h.View.NowPlayingStatusText);
        h.AirPlay.Drop("Connection lost", true);
        h.Run();
        Assert.Equal("Lost, retrying in 4s", h.View.NowPlayingStatusText); // cleared once ready (a quick drop: 4 s)
    }

    [Fact]
    public void A_PIN_typed_before_the_TV_shows_PIN_2_is_held_until_it_does()
    {
        var h = PairedStepOne();
        var ap = h.AirPlay;
        h.Controller.SubmitPin("4321");
        h.Run();
        Assert.Null(ap.PinGiven);
        ap.ShowPin();
        h.Run();
        Assert.Equal("4321", ap.PinGiven);
        Assert.Equal("Pairing… working, step 2 of 2 (about 5 s)", h.View.StatusText);
    }

    [Fact]
    public void Pair_during_step_two_closes_it_and_starts_over()
    {
        var h = PairedStepOne();
        var ap = h.AirPlay;
        h.Controller.Pair();
        h.Run();
        Assert.True(ap.Closed);
        ap.Drop("closed", false); // a late event from the old session changes nothing
        h.Run();
        Assert.Equal("Discovering…", h.View.StatusText);
        h.DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter PIN 1 of 2 shown on the TV", h.View.StatusText);
    }

    // ---------------------------------------------------------------- the AirPlay session

    [Fact]
    public void Without_airplay_credentials_status_reads_Pair_to_enable_Now_Playing()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(), nowPlaying: true);
        h.Start();
        Assert.Equal("Pair to enable Now Playing", h.View.NowPlayingStatusText);
        Assert.False(h.View.NowPlayingConnectedShown);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Equal("Pair to enable Now Playing", h.View.NowPlayingStatusText);
        Assert.Empty(h.AirPlaySessions);
    }

    [Fact]
    public void Invalid_airplay_credentials_say_so()
    {
        var h = Connected(nowPlaying: true, airPlayCredentials: "not:credentials");
        Assert.Equal("AirPlay credentials invalid", h.View.NowPlayingStatusText);
        Assert.Empty(h.AirPlaySessions);
    }

    [Fact]
    public void Airplay_starts_after_the_remote_connects_and_stops_when_it_drops()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(), nowPlaying: true,
            savedAirPlayCredentials: AirPlayCreds);
        h.Start();
        Assert.Equal("Waiting for the remote connection", h.View.NowPlayingStatusText);
        Assert.Equal(AirPlayCreds, h.View.AirPlayCredentialsShown);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        var ap = h.AirPlay;
        Assert.Single(h.AirPlaySessions);
        Assert.Equal(AirPlayCreds, ap.ConnectedWith.Format());
        ap.Ready();
        ap.Show(MusicTrack(h));
        h.Run();
        Assert.True(h.View.NowPlayingConnectedShown);
        Assert.Equal("Acid Pogo", h.View.NowPlayingShown.Title);

        h.Connection.Drop("reset");
        h.Run();
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.True(ap.Closed);
        Assert.False(h.View.NowPlayingConnectedShown);
        Assert.Equal("Waiting for the remote connection", h.View.NowPlayingStatusText);
        Assert.Equal("", h.View.NowPlayingShown.Title);
        Assert.Equal("", h.View.NowPlayingShown.State);

        h.Advance(2);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Equal(2, h.AirPlaySessions.Count);
        Assert.Equal(new[] { "Connect" }, h.AirPlay.Calls);
    }

    [Fact]
    public void Airplay_drop_keeps_the_remote_working_and_reconnects()
    {
        var h = NowPlayingReady();
        var ap = h.AirPlay;
        ap.Show(MusicTrack(h));
        h.Run();
        ap.Drop("Connection lost", true);
        h.Run();
        Assert.Equal("Lost, retrying in 2s", h.View.NowPlayingStatusText);
        Assert.False(h.View.NowPlayingConnectedShown);
        Assert.Equal("", h.View.NowPlayingShown.Title);
        Assert.Equal("Connected", h.View.StatusText);

        h.Controller.Key(RemoteKey.Select, true);
        h.Controller.Key(RemoteKey.Select, false);
        h.Pump();
        Assert.Equal(new[] { (6L, 1L), (6L, 2L) }, HidPresses(h));

        h.Advance(1.9);
        Assert.Single(h.AirPlaySessions);
        h.Advance(0.1);
        Assert.Equal(2, h.AirPlaySessions.Count);
        Assert.Equal("Connecting…", h.View.NowPlayingStatusText);
        h.AirPlay.Ready();
        h.Run();
        Assert.Equal("Connected", h.View.NowPlayingStatusText);
        Assert.True(h.View.NowPlayingConnectedShown);
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Quick_airplay_drops_back_off_and_a_stable_session_resets_the_backoff()
    {
        var h = NowPlayingReady();
        h.AirPlay.Drop("Connection lost", true);
        h.Run();
        Assert.Equal("Lost, retrying in 2s", h.View.NowPlayingStatusText);
        h.Advance(2);
        h.AirPlay.Ready();
        h.Run();
        h.AirPlay.Drop("Connection lost", true);
        h.Run();
        Assert.Equal("Lost, retrying in 4s", h.View.NowPlayingStatusText);
        h.Advance(4);
        h.AirPlay.Drop("Connection refused", true); // never got ready
        h.Run();
        Assert.Equal("Lost, retrying in 8s", h.View.NowPlayingStatusText);
        h.Advance(8);
        h.AirPlay.Drop("Connection refused", true);
        h.Run();
        Assert.Equal("Lost, retrying in 30s", h.View.NowPlayingStatusText);
        h.Advance(30);
        h.AirPlay.Drop("Connection refused", true);
        h.Run();
        Assert.Equal("Lost, retrying in 30s", h.View.NowPlayingStatusText);
        h.Advance(30);
        h.AirPlay.Ready();
        h.Run();
        h.Advance(30); // up for 30 s: stable
        h.AirPlay.Drop("Connection lost", true);
        h.Run();
        Assert.Equal("Lost, retrying in 2s", h.View.NowPlayingStatusText);
    }

    [Fact]
    public void An_airplay_start_failure_keeps_the_remote_connected()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(), nowPlaying: true,
            savedAirPlayCredentials: AirPlayCreds);
        int made = 0;
        var factory = h.Controller.AirPlaySessionFactory;
        h.Controller.AirPlaySessionFactory = (o, e) =>
        {
            if (made++ == 0) throw new InvalidOperationException("no sockets left");
            return factory(o, e);
        };
        h.Start();
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.View.IsConnected);
        Assert.Equal("Lost, retrying in 2s", h.View.NowPlayingStatusText);
        Assert.Single(h.Tcp.Connections);

        h.Controller.Key(RemoteKey.Select, true);
        h.Pump();
        Assert.Equal(new[] { (6L, 1L) }, HidPresses(h));

        h.Advance(2);
        Assert.Single(h.AirPlaySessions);
        Assert.Equal("Connecting…", h.View.NowPlayingStatusText);
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void An_unexpected_Now_Playing_exception_reaches_the_error_log()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(), nowPlaying: true,
            savedAirPlayCredentials: AirPlayCreds);
        h.Controller.AirPlaySessionFactory = (o, e) => throw new InvalidOperationException("no sockets left");
        h.Start();
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        var error = Assert.Single(h.Log.ErrorLines());
        Assert.StartsWith("Now Playing: AirPlay start failed: InvalidOperationException: no sockets left", error);
    }

    [Fact]
    public void Airplay_pair_required_stops_without_retrying()
    {
        var h = NowPlayingReady();
        h.AirPlay.Drop("Pair required: the Apple TV no longer knows us", false);
        h.Run();
        Assert.Equal("Pair required", h.View.NowPlayingStatusText);
        h.Advance(60);
        Assert.Single(h.AirPlaySessions);
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Airplay_credentials_set_from_the_program_are_saved_and_used()
    {
        var h = Connected(nowPlaying: true);
        Assert.Equal("Pair to enable Now Playing", h.View.NowPlayingStatusText);
        h.Controller.SetAirPlayCredentials("garbage");
        h.Run();
        Assert.Equal("AirPlay credentials invalid", h.View.NowPlayingStatusText);
        Assert.Empty(h.AirPlaySessions);
        h.Controller.SetAirPlayCredentials(AirPlayCreds);
        h.Run();
        Assert.Equal(AirPlayCreds, h.Files.Files[AirPlayFile]);
        Assert.Equal(AirPlayCreds, h.View.AirPlayCredentialsShown);
        Assert.Single(h.AirPlaySessions);
        Assert.Equal(AirPlayCreds, h.AirPlay.ConnectedWith.Format());
        Assert.Equal("Connecting…", h.View.NowPlayingStatusText);
    }

    // ---------------------------------------------------------------- outputs

    [Fact]
    public void Now_playing_fields_are_formatted()
    {
        var h = NowPlayingReady();
        h.AirPlay.Show(MusicTrack(h));
        h.Run();
        var v = h.View.NowPlayingShown;
        Assert.Equal("Music", v.App);
        Assert.Equal("Acid Pogo", v.Title);
        Assert.Equal("Steve Aoki & Reinier Zonneveld", v.Artist);
        Assert.Equal("Acid Pogo (feat. Sofiloud) - Single", v.Album);
        Assert.Equal("Techno", v.Genre);
        Assert.Equal("Playing", v.State);
        Assert.True(v.Playing);
        Assert.Equal("2:02", v.DurationText);
        Assert.Equal(122, v.Duration);
        Assert.Equal("1:02", v.PositionText); // 61.5 s rounds to 62
        Assert.Equal(62, v.Position);
        Assert.Equal(32949, v.Progress); // 61.5 / 122.32 of 65535
        Assert.Equal(2, v.RepeatState); // All
        Assert.False(v.Shuffle);
        Assert.True(v.CanSeek);

        // The other texts and scales.
        var cases = new (int? State, string Text)[]
        {
            (Mrp.State.Paused, "Paused"), (Mrp.State.Stopped, "Stopped"), (Mrp.State.Interrupted, "Loading"),
            (Mrp.State.Seeking, "Seeking"), (null, "Idle"),
        };
        foreach (var (state, text) in cases)
        {
            var n = MusicTrack(h);
            n.State = state;
            h.AirPlay.Show(n);
            h.Run();
            Assert.Equal(text, h.View.NowPlayingShown.State);
            Assert.False(h.View.NowPlayingShown.Playing);
        }
        foreach (var (repeat, value) in new (int?, int)[] { (Mrp.Repeat.Off, 0), (Mrp.Repeat.One, 1), (Mrp.Repeat.All, 2), (null, 0) })
        {
            h.AirPlay.Show(MusicTrack(h, repeat: repeat));
            h.Run();
            Assert.Equal(value, h.View.NowPlayingShown.RepeatState);
        }
        foreach (var (shuffle, on) in new (int?, bool)[] { (Mrp.Shuffle.Off, false), (Mrp.Shuffle.Albums, true), (Mrp.Shuffle.Songs, true), (null, false) })
        {
            h.AirPlay.Show(MusicTrack(h, shuffle: shuffle));
            h.Run();
            Assert.Equal(on, h.View.NowPlayingShown.Shuffle);
        }

        // An episode: the series stands in for the artist; an hour or more shows h:mm:ss.
        h.AirPlay.Show(new NowPlaying
        {
            App = "Plex", Bundle = "com.plexapp.plex", Title = "What It Takes", Series = "Succession", Album = "Season 3",
            State = Mrp.State.Paused, Duration = 3600.4, Elapsed = 3599.5, Timestamp = 818387904.655044, Rate = 0,
        });
        h.Run();
        v = h.View.NowPlayingShown;
        Assert.Equal("Succession", v.Artist);
        Assert.Equal("1:00:00", v.DurationText);
        Assert.Equal(3600, v.Duration);
        Assert.Equal("1:00:00", v.PositionText);
        Assert.False(v.CanSeek);

        // An app with only its bundle, and nothing known: blanks.
        h.AirPlay.Show(new NowPlaying { Bundle = "com.netflix.Netflix" });
        h.Run();
        v = h.View.NowPlayingShown;
        Assert.Equal("com.netflix.Netflix", v.App);
        Assert.Equal("", v.State);
        Assert.Equal("", v.Title);
        Assert.Equal("", v.PositionText);
        Assert.Equal("", v.DurationText);
        Assert.Equal(0, v.Position);
        Assert.Equal(0, v.Duration);
        Assert.Equal(0, v.Progress);
        h.AirPlay.Show(new NowPlaying());
        h.Run();
        Assert.Equal("", h.View.NowPlayingShown.App);
    }

    [Fact]
    public void Position_advances_each_second_while_playing_and_freezes_when_paused()
    {
        var h = NowPlayingReady();
        h.AirPlay.Show(MusicTrack(h, elapsed: 10));
        h.Run();
        Assert.Equal(10, h.View.NowPlayingShown.Position);
        Assert.Equal("0:10", h.View.NowPlayingShown.PositionText);
        h.Advance(1);
        Assert.Equal(11, h.View.NowPlayingShown.Position);
        Assert.Equal("0:11", h.View.NowPlayingShown.PositionText);
        h.Advance(3);
        Assert.Equal(14, h.View.NowPlayingShown.Position);
        Assert.Equal((int)Math.Floor(14 / 122.32394557823129 * 65535 + 0.5), h.View.NowPlayingShown.Progress);
        Assert.Equal("Acid Pogo", h.View.NowPlayingShown.Title);

        Assert.Equal(1, h.Scheduler.PendingWithin(TimeSpan.FromSeconds(1))); // the position timer
        h.AirPlay.Show(MusicTrack(h, state: Mrp.State.Paused, elapsed: 14));
        h.Run();
        Assert.Equal(0, h.Scheduler.PendingWithin(TimeSpan.FromSeconds(1))); // no timer while paused
        int calls = h.View.NowPlayingCalls;
        h.Advance(10);
        Assert.Equal(0, h.Scheduler.PendingWithin(TimeSpan.FromSeconds(1)));
        Assert.Equal(calls, h.View.NowPlayingCalls);
        Assert.Equal(14, h.View.NowPlayingShown.Position);
        Assert.Equal("Paused", h.View.NowPlayingShown.State);

        // Playing again: the timer comes back; the end of the track caps the position.
        h.AirPlay.Show(MusicTrack(h, elapsed: 120));
        h.Run();
        h.Advance(5);
        Assert.Equal(122, h.View.NowPlayingShown.Position);
        Assert.Equal(65535, h.View.NowPlayingShown.Progress);

        // A drop stops the timer.
        h.AirPlay.Drop("Connection lost", true);
        h.Run();
        calls = h.View.NowPlayingCalls;
        h.Advance(1.5); // before the reconnect
        Assert.Equal(calls, h.View.NowPlayingCalls);
    }

    [Fact]
    public void A_pause_without_a_fresh_elapsed_holds_the_position_reached()
    {
        // Seen on hardware: the Apple TV pauses and re-sends the anchor it played from
        // (elapsed and timestamp unchanged), which would show the anchor, not where it stopped.
        var h = NowPlayingReady();
        var playing = MusicTrack(h, elapsed: 10);
        h.AirPlay.Show(playing);
        h.Run();
        h.Advance(20);
        Assert.Equal(30, h.View.NowPlayingShown.Position);

        // (a) Paused with the same elapsed/timestamp: the position reached is held while paused.
        var paused = MusicTrack(h, state: Mrp.State.Paused, elapsed: 10);
        paused.Timestamp = playing.Timestamp;
        h.AirPlay.Show(paused);
        h.Run();
        Assert.Equal("Paused", h.View.NowPlayingShown.State);
        Assert.Equal(30, h.View.NowPlayingShown.Position);
        Assert.Equal("0:30", h.View.NowPlayingShown.PositionText);
        Assert.Equal((int)Math.Floor(30 / 122.32394557823129 * 65535 + 0.5), h.View.NowPlayingShown.Progress);
        h.Advance(15);
        Assert.Equal(30, h.View.NowPlayingShown.Position);
        h.AirPlay.Show(paused); // the same pause again (a metadata update): still held
        h.Run();
        Assert.Equal(30, h.View.NowPlayingShown.Position);

        // (b) Playing again with the same elapsed/timestamp: it continues from the held point.
        var resumed = MusicTrack(h, elapsed: 10);
        resumed.Timestamp = playing.Timestamp;
        h.AirPlay.Show(resumed);
        h.Run();
        Assert.Equal(30, h.View.NowPlayingShown.Position);
        h.Advance(3);
        Assert.Equal(33, h.View.NowPlayingShown.Position);

        // Paused again, still the same pair: held at the new point.
        h.AirPlay.Show(paused);
        h.Run();
        h.Advance(5);
        Assert.Equal(33, h.View.NowPlayingShown.Position);

        // (c) A pause with a fresh elapsed: that value is used.
        h.AirPlay.Show(MusicTrack(h, state: Mrp.State.Paused, elapsed: 50));
        h.Run();
        Assert.Equal(50, h.View.NowPlayingShown.Position);
        h.Advance(5);
        Assert.Equal(50, h.View.NowPlayingShown.Position);
    }

    [Fact]
    public void A_held_position_is_dropped_by_a_new_anchor_and_capped_at_the_end()
    {
        var h = NowPlayingReady();
        var playing = MusicTrack(h, elapsed: 10);
        h.AirPlay.Show(playing);
        h.Run();
        h.Advance(20);
        var paused = MusicTrack(h, state: Mrp.State.Paused, elapsed: 10);
        paused.Timestamp = playing.Timestamp;
        h.AirPlay.Show(paused);
        h.Run();
        Assert.Equal(30, h.View.NowPlayingShown.Position);

        // A seek re-anchors (a different pair): the hold is gone, even if paused again on that pair.
        var seeked = MusicTrack(h, elapsed: 80);
        h.AirPlay.Show(seeked);
        h.Run();
        Assert.Equal(80, h.View.NowPlayingShown.Position);
        h.Advance(2);
        Assert.Equal(82, h.View.NowPlayingShown.Position);

        // A different track paused on the same pair is not held.
        var other = MusicTrack(h, state: Mrp.State.Paused, elapsed: 80);
        other.Timestamp = seeked.Timestamp;
        other.Title = "Another Song";
        h.AirPlay.Show(other);
        h.Run();
        Assert.Equal(80, h.View.NowPlayingShown.Position);

        // Paused past the end on the same pair: held at the duration.
        var late = MusicTrack(h, elapsed: 120);
        h.AirPlay.Show(late);
        h.Run();
        h.Advance(30);
        var lateStop = MusicTrack(h, state: Mrp.State.Stopped, elapsed: 120);
        lateStop.Timestamp = late.Timestamp;
        h.AirPlay.Show(lateStop);
        h.Run();
        Assert.Equal(122, h.View.NowPlayingShown.Position);
        Assert.Equal(65535, h.View.NowPlayingShown.Progress);
    }

    // ---------------------------------------------------------------- inputs

    [Fact]
    public void An_ignored_seek_shows_the_position_again()
    {
        // A panel slider sharing NP_Seek_Progress and NP_Progress goes back to where the track is.
        var h = NowPlayingReady();
        var ap = h.AirPlay;
        ap.Show(MusicTrack(h, elapsed: 30, canSeek: false));
        h.Run();
        var before = h.View.NowPlayingShown;
        int calls = h.View.NowPlayingCalls;
        h.Controller.NpSeekProgress(60000);
        h.Run();
        Assert.Empty(ap.Sent);
        Assert.Equal(calls + 1, h.View.NowPlayingCalls);
        Assert.Equal(30, h.View.NowPlayingShown.Position);
        Assert.Equal(before.Progress, h.View.NowPlayingShown.Progress);

        // Nothing with a duration: shown again too (blank position, progress 0).
        ap.Show(new NowPlaying { App = "Netflix", Bundle = "com.netflix.Netflix", State = Mrp.State.Playing });
        h.Run();
        calls = h.View.NowPlayingCalls;
        h.Controller.NpSeekProgress(60000);
        h.Run();
        Assert.Equal(calls + 1, h.View.NowPlayingCalls);
        Assert.Equal(0, h.View.NowPlayingShown.Progress);

        // A seek that is sent is not re-shown: the Apple TV answers with the new position.
        ap.Show(MusicTrack(h, elapsed: 30));
        h.Run();
        calls = h.View.NowPlayingCalls;
        h.Controller.NpSeekProgress(60000);
        h.Run();
        Assert.Single(ap.Sent);
        Assert.Equal(calls, h.View.NowPlayingCalls);
    }

    [Fact]
    public void Seek_is_dropped_when_the_app_does_not_allow_it()
    {
        var h = NowPlayingReady();
        var ap = h.AirPlay;
        h.Controller.NpSeek(30);
        h.Controller.NpSeekProgress(1000);
        h.Run();
        Assert.Empty(ap.Sent);
        Assert.True(h.Log.Has("seek ignored: nothing with a duration is playing"));

        ap.Show(MusicTrack(h, canSeek: false));
        h.Run();
        h.Controller.NpSeek(30);
        h.Controller.NpSeekProgress(1000);
        h.Run();
        Assert.Empty(ap.Sent);
        Assert.True(h.Log.Has("seek ignored: Music does not allow seeking"));

        // Allowed again, but Now Playing not connected.
        ap.Show(MusicTrack(h));
        h.Run();
        ap.Drop("Connection lost", true);
        h.Run();
        h.Controller.NpSeek(30);
        h.Run();
        Assert.Empty(ap.Sent);
    }

    [Fact]
    public void Seek_progress_maps_0_to_65535_onto_the_duration()
    {
        var h = NowPlayingReady();
        var ap = h.AirPlay;
        var n = MusicTrack(h);
        n.Duration = 120;
        ap.Show(n);
        h.Run();
        h.Controller.NpSeekProgress(65535);
        h.Controller.NpSeekProgress(32768);
        h.Controller.NpSeekProgress(0);
        h.Controller.NpSeekProgress(70000); // past the end: the end
        h.Controller.NpSeek(42.5);
        h.Controller.NpSeek(500); // past the end: the end
        h.Run();
        var seconds = ap.Sent.Select(SeekSeconds).ToList();
        Assert.Equal(6, seconds.Count);
        Assert.Equal(120.0, seconds[0], 9);
        Assert.Equal(32768 / 65535.0 * 120, seconds[1], 9);
        Assert.Equal(0.0, seconds[2], 9);
        Assert.Equal(120.0, seconds[3], 9);
        Assert.Equal(42.5, seconds[4], 9);
        Assert.Equal(120.0, seconds[5], 9);
        Assert.True(h.Log.Has("seek to 42.5 s"));
    }

    [Fact]
    public void Repeat_cycles_and_shuffle_toggles_with_the_mrp_commands()
    {
        var h = NowPlayingReady();
        var ap = h.AirPlay;

        // Off → All → One → Off, as the iPhone's Now Playing screen steps.
        foreach (var (from, to) in new (int?, int)[]
                 { (Mrp.Repeat.Off, Mrp.Repeat.All), (Mrp.Repeat.All, Mrp.Repeat.One), (Mrp.Repeat.One, Mrp.Repeat.Off), (null, Mrp.Repeat.All) })
        {
            ap.Show(MusicTrack(h, repeat: from));
            h.Run();
            ap.Sent.Clear();
            h.Controller.NpRepeat();
            h.Run();
            var (cmd, options) = Command(Assert.Single(ap.Sent));
            Assert.Equal(Mrp.Cmd.ChangeRepeat, cmd);
            Assert.Equal(to, Protobuf.Int(options, 10));
        }

        foreach (var (from, to) in new (int?, int)[]
                 { (Mrp.Shuffle.Off, Mrp.Shuffle.Songs), (Mrp.Shuffle.Songs, Mrp.Shuffle.Off), (Mrp.Shuffle.Albums, Mrp.Shuffle.Off), (null, Mrp.Shuffle.Songs) })
        {
            ap.Show(MusicTrack(h, shuffle: from));
            h.Run();
            ap.Sent.Clear();
            h.Controller.NpShuffle();
            h.Run();
            var (cmd, options) = Command(Assert.Single(ap.Sent));
            Assert.Equal(Mrp.Cmd.ChangeShuffle, cmd);
            Assert.Equal(to, Protobuf.Int(options, 11));
        }

        ap.Sent.Clear();
        h.Controller.NpPlayPause();
        h.Controller.NpNext();
        h.Controller.NpPrevious();
        h.Run();
        Assert.Equal(new[] { Mrp.Cmd.Toggle, Mrp.Cmd.Next, Mrp.Cmd.Previous }, ap.Sent.Select(b => Command(b).Cmd));

        // Not connected: logged and dropped.
        ap.Drop("Connection lost", true);
        h.Run();
        ap.Sent.Clear();
        h.Controller.NpPlayPause();
        h.Controller.NpRepeat();
        h.Run();
        Assert.Empty(ap.Sent);
        Assert.True(h.Log.Has("play/pause ignored: Now Playing not connected"));
        Assert.True(h.Log.Has("repeat ignored: Now Playing not connected"));
    }

    [Fact]
    public void Now_playing_inputs_are_ignored_with_Now_Playing_off()
    {
        var h = Connected();
        h.Controller.NpPlayPause();
        h.Controller.NpSeek(10);
        h.Controller.NpSeekProgress(1000);
        h.Controller.SetAirPlayCredentials(AirPlayCreds);
        h.Run();
        Assert.Empty(h.AirPlaySessions);
        Assert.Equal(0, h.View.NowPlayingCalls); // an ignored seek shows nothing either
        Assert.False(h.Files.Files.ContainsKey(AirPlayFile));
        Assert.True(h.Log.Has("play/pause ignored: Now Playing not connected"));
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Unpair_clears_both_credentials()
    {
        var h = NowPlayingReady();
        var ap = h.AirPlay;
        Assert.True(h.Files.Files.ContainsKey("Living_Room.txt"));
        Assert.True(h.Files.Files.ContainsKey(AirPlayFile));
        h.Controller.Unpair();
        h.Run();
        Assert.True(ap.Closed);
        Assert.False(h.Files.Files.ContainsKey("Living_Room.txt"));
        Assert.False(h.Files.Files.ContainsKey(AirPlayFile));
        Assert.Equal("", h.View.CredentialsShown);
        Assert.Equal("", h.View.AirPlayCredentialsShown);
        Assert.Equal("Not paired", h.View.StatusText);
        Assert.Equal("Pair to enable Now Playing", h.View.NowPlayingStatusText);
        Assert.False(h.View.NowPlayingConnectedShown);
        h.Advance(60);
        Assert.Single(h.AirPlaySessions);
    }
}
