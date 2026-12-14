using System.Reflection;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Companion;
using AppleTvIp.Core.Tests.Fakes;
using static AppleTvIp.Core.Tests.Controller.ControllerHarness;

namespace AppleTvIp.Core.Tests.Controller;

/// <summary>Discovery, pairing, connection and status (ports tests/test_controller.lua).</summary>
public class ControllerConnectionTests
{
    private static (byte Type, OpackDict Msg) FirstFrame(FakeTcpConnection c) => FakeAppleTvSide.OpenFrame(c.Written[0]);

    // ---------------------------------------------------------------- test_controller.lua

    [Fact]
    public void No_credentials_gives_Not_paired_and_sends_nothing()
    {
        var h = new ControllerHarness();
        h.Start();
        h.Advance(5);
        Assert.Equal("Not paired", h.View.StatusText);
        Assert.Equal(StatusCode.Compromised, h.View.StatusCode);
        Assert.Empty(h.Tcp.Connections);
        Assert.Empty(h.Udp.Sent);
        Assert.False(h.View.IsConnected);
    }

    [Fact]
    public void Malformed_credentials_give_Credentials_invalid()
    {
        var h = new ControllerHarness();
        h.Controller.SetCredentials("not-a-credential");
        h.Start();
        h.Advance(5);
        Assert.Equal("Credentials invalid", h.View.StatusText);
        Assert.Equal(StatusCode.Compromised, h.View.StatusCode);
        Assert.Empty(h.Udp.Sent);

        var fromFile = new ControllerHarness(savedCredentials: "not-a-credential");
        fromFile.Start();
        Assert.Equal("Credentials invalid", fromFile.View.StatusText);
    }

    [Fact]
    public void Discovery_by_name_over_multicast_connects_to_the_SRV_port_and_sends_PV_Start()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        h.Start();
        Assert.Equal("Discovering…", h.View.StatusText);
        Assert.Equal(StatusCode.Initializing, h.View.StatusCode);
        Assert.Equal("224.0.0.251", h.Udp.Sent[0].Host);
        Assert.Equal(5353, h.Udp.Sent[0].Port);
        var query = AppleTvIp.Core.Net.Mdns.Parse(h.Udp.Sent[0].Data);
        Assert.Empty(query.Records); // a question only

        h.AnswerDiscovery();
        var c = Assert.Single(h.Tcp.Connections);
        Assert.Equal(AtvIp, c.Host);
        Assert.Equal(AtvPort, c.Port);
        Assert.Equal("Connecting…", h.View.StatusText);

        h.Accept();
        var (type, msg) = FirstFrame(c);
        Assert.Equal(FrameType.PvStart, type);
        Assert.Equal(4L, msg["_auTy"]);
        Assert.Equal(32, FakeAppleTvSide.Pd(msg)[Tlv8Type.PublicKey].Length);
        Assert.Equal("Connecting…", h.View.StatusText);
    }

    [Fact]
    public void An_IP_address_sends_the_query_straight_to_that_IP()
    {
        var h = new ControllerHarness(ipAddress: AtvIp, savedCredentials: ValidCreds);
        h.Start();
        Assert.Equal(AtvIp, h.Udp.Sent[0].Host);
        Assert.Equal(5353, h.Udp.Sent[0].Port);
    }

    [Fact]
    public void Apple_TV_not_found_after_4_tries_then_retries_15_s_later()
    {
        var h = new ControllerHarness(deviceName: "Nowhere", savedCredentials: ValidCreds);
        h.Start(); // t = 0.5: try 1
        h.Advance(4.5); // t = 5.0: try 4
        Assert.Equal(4, h.Udp.Sent.Count);
        Assert.Equal("Discovering…", h.View.StatusText);
        h.AnswerDiscovery(); // Living Room is not the one asked for
        Assert.Empty(h.Tcp.Connections);

        h.Advance(1.5); // t = 6.5
        Assert.Equal("Apple TV not found", h.View.StatusText);
        Assert.Equal(StatusCode.NotPresent, h.View.StatusCode);
        Assert.Equal(4, h.Udp.Sent.Count);

        h.Advance(14.9);
        Assert.Equal(4, h.Udp.Sent.Count);
        h.Advance(0.1); // t = 21.5
        Assert.Equal(5, h.Udp.Sent.Count);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void Dropped_connection_retries_after_2_s_with_a_fresh_discovery()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        h.Start();
        h.AnswerDiscovery();
        var c = h.Accept();
        c.Drop("closed by peer");
        h.Run();
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.True(c.Closed);

        int before = h.Udp.Sent.Count;
        h.Advance(2);
        Assert.Equal(before + 1, h.Udp.Sent.Count);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void Pair_connects_and_sends_PS_Start_and_Unpair_clears_the_credentials_and_the_file()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        h.Start();
        h.Advance(0.5);
        h.Controller.Pair();
        h.Run();
        Assert.Equal("Discovering…", h.View.StatusText);
        h.AnswerDiscovery();
        Assert.Equal("Pairing… starting", h.View.StatusText);
        var c = h.Accept();
        Assert.Single(h.Tcp.Connections);
        Assert.Equal(FrameType.PsStart, FirstFrame(c).Type);

        h.Controller.Unpair();
        h.Run();
        Assert.Equal("", h.View.CredentialsShown);
        Assert.Equal("Not paired", h.View.StatusText);
        Assert.Equal(StatusCode.Compromised, h.View.StatusCode);
        Assert.False(h.Files.Files.ContainsKey("Living_Room.txt"));
        Assert.True(c.Closed);
    }

    [Fact]
    public void With_an_IP_set_the_reported_name_replaces_Device_name()
    {
        var h = new ControllerHarness(ipAddress: AtvIp, deviceName: "Wrong Name", savedCredentials: ValidCreds);
        h.Start();
        h.AnswerDiscovery();
        Assert.Single(h.Tcp.Connections);
        Assert.Equal("Living Room", h.View.DeviceNameShown);
    }

    [Fact]
    public void Credentials_stay_keyed_by_IP()
    {
        var h = new ControllerHarness(ipAddress: AtvIp, deviceName: "Anything");
        h.Start();
        h.Advance(1.5);
        h.Controller.SetCredentials(ValidCreds);
        h.Run();
        Assert.Equal(ValidCreds, h.Files.Files["10_0_5_118.txt"]);
        Assert.Equal(ValidCreds, h.View.CredentialsShown);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void Re_sent_identical_credentials_do_not_reconnect()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Pump();
        Assert.True(h.View.IsConnected);
        Assert.Single(h.Tcp.Connections);
        string shown = h.View.CredentialsShown;
        Assert.NotEqual("", shown);
        h.Files.Files.Clear();
        h.Controller.SetCredentials("  " + shown.ToUpperInvariant() + " \n");
        h.Run();
        h.Advance(5);
        Assert.Single(h.Tcp.Connections);
        Assert.True(h.View.IsConnected);
        Assert.Empty(h.Files.Files);
    }

    [Fact]
    public void Pair_pressed_before_the_startup_connect_is_not_cut_off()
    {
        var h = new ControllerHarness();
        h.Controller.Start();
        h.Controller.Pair();
        h.Advance(2);
        Assert.StartsWith("Discovering", h.View.StatusText);
        Assert.DoesNotContain("Not paired", h.View.StatusHistory);
    }

    // ---------------------------------------------------------------- pairing and session

    [Fact]
    public void Pair_then_PIN_then_verify_then_session_start_reaches_Connected()
    {
        var h = new ControllerHarness();
        h.Start();
        Assert.Equal("Not paired", h.View.StatusText);

        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter the PIN shown on the TV", h.View.StatusText);
        Assert.Equal(StatusCode.Initializing, h.View.StatusCode);
        Assert.True(h.View.PinNeededShown);
        var pairing = h.Connection;
        var pairingPeer = h.Peer;

        h.Controller.SubmitPin("1234");
        h.Run();
        Assert.Contains("Pairing… working (about 5 s)", h.View.StatusHistory);
        Assert.False(h.View.PinNeededShown);
        h.Pump();
        Assert.True(pairingPeer.Side.PinAccepted);
        Assert.True(pairingPeer.Side.ClientSetupSignatureValid);
        Assert.Equal("Apple TV to Crestron IP Plugin", pairingPeer.Side.ClientName);
        Assert.True(pairing.Closed);

        string saved = h.Files.Files["Living_Room.txt"];
        Assert.Equal(saved, h.View.CredentialsShown);
        var creds = Credentials.Parse(saved);
        Assert.Equal(FakeAppleTvSide.AtvLtpk, creds.Ltpk);
        Assert.Equal(FakeAppleTvSide.AtvId, creds.AtvId);
        Assert.Equal(pairingPeer.Side.ClientPairingId, creds.ClientId);

        // Paired: a fresh discovery, then pair-verify and the session start.
        Assert.Equal("Discovering…", h.View.StatusText);
        h.DiscoverConnectAndPump();
        var peer = h.Peer;
        Assert.True(peer.Verified);
        Assert.Null(peer.Error);
        Assert.Equal(2, h.Tcp.Connections.Count);
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Equal(StatusCode.Ok, h.View.StatusCode);
        Assert.True(h.View.IsConnected);

        var names = peer.Received.Select(m => (string)m["_i"]).ToArray();
        Assert.Equal(AppleTvPeer.StartupRequests.Concat(new[] { "_interest", "FetchLaunchableApplicationsEvent" }), names);
        var info = (OpackDict)peer.Received[0]["_c"];
        Assert.Equal("Apple TV to Crestron IP Plugin", info["name"]);
        Assert.Equal(creds.ClientId, info["_idsID"]);
        string idHex = new string(System.Text.Encoding.ASCII.GetString(creds.ClientId)
            .Where(Uri.IsHexDigit).Take(12).ToArray()).ToLowerInvariant();
        Assert.Equal(idHex, info["_i"]);
        Assert.Equal("iPhone10,6", info["model"]);
        Assert.Equal(512L, info["_cf"]);
        var touch = (OpackDict)peer.Received[1]["_c"];
        Assert.Equal(1000.0, touch["_width"]);
        var start = (OpackDict)peer.Received[2]["_c"];
        Assert.Equal("com.apple.tvremoteservices", start["_srvT"]);
        Assert.Equal(1L, peer.Received[5]["_t"]); // _interest is an event
        var interest = (OpackArray)((OpackDict)peer.Received[5]["_c"])["_regEvents"];
        Assert.Equal(new object[] { "_iMC" }, interest.ToArray());
    }

    [Fact]
    public void Wrong_PIN_shows_Wrong_PIN_and_does_not_retry()
    {
        var h = new ControllerHarness();
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        h.Controller.SubmitPin("9999");
        h.Pump();
        Assert.False(h.Peer.Side.PinAccepted);
        Assert.Equal("Wrong PIN", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.True(h.Connection.Closed);
        int queries = h.Udp.Sent.Count;
        h.Advance(60);
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void A_bad_Apple_TV_signature_in_pair_verify_gives_Pair_required_without_retrying()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Side.BadSignature = true;
        h.Pump();
        Assert.Equal("Pair required", h.View.StatusText);
        Assert.Equal(StatusCode.Compromised, h.View.StatusCode);
        h.Advance(60);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void Pairing_interrupted_by_a_dropped_connection_asks_to_press_Pair_again()
    {
        var h = new ControllerHarness();
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        h.Connection.Drop("reset");
        h.Run();
        Assert.Equal("Pairing interrupted; press Pair to try again", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.False(h.View.PinNeededShown);
        h.Advance(60);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void A_session_frame_that_fails_to_decrypt_reconnects()
    {
        var h = Connected();
        h.Connection.Deliver(h.Peer.GarbageFrame());
        h.Run();
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.False(h.View.IsConnected);
        Assert.True(h.Log.Has("session error: frame failed authentication"));
        Assert.True(h.Connection.Closed);
    }

    [Fact]
    public void An_exception_in_a_session_callback_becomes_a_session_error_and_a_retry()
    {
        FlakyScheduler flaky = null;
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(),
            wrapScheduler: s => flaky = new FlakyScheduler(s));
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        // The _systemInfo reply callback (run inside Session.Receive) sends _touchStart and
        // arms its timeout: make that timer throw.
        h.Peer.Responders["_systemInfo"] = _ =>
        {
            flaky.ThrowOnNextAfter = true;
            return new OpackDict();
        };
        h.Pump(); // must not throw out of the scheduler
        Assert.True(h.Log.Has("session error: scheduler refused a timer"));
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.True(h.Connection.Closed);
        h.Advance(2);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void An_unexpected_exception_reaches_the_error_log_and_becomes_a_retry()
    {
        FlakyScheduler flaky = null;
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format(),
            wrapScheduler: s => flaky = new FlakyScheduler(s));
        h.Controller.Start();
        h.Run();
        flaky.ThrowOnNextAfter = true; // the start-up connect's discovery timer
        h.Advance(0.5);
        var error = Assert.Single(h.Log.ErrorLines());
        Assert.StartsWith("connect failed: InvalidOperationException: scheduler refused a timer", error);
        Assert.DoesNotContain(FakeAppleTvSide.Creds().Format().Substring(0, 16), error); // never the credentials
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
    }

    [Fact]
    public void A_view_that_throws_is_logged_and_the_session_carries_on()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.View.OnConnected = on =>
        {
            if (on) throw new InvalidOperationException("boom");
        };
        h.Start();
        h.DiscoverConnectAndPump(); // must not throw out of the scheduler
        Assert.True(h.Log.Has("boom"));
        Assert.StartsWith("view Connected failed: InvalidOperationException: boom", Assert.Single(h.Log.ErrorLines()));
        Assert.Equal("Connected", h.View.StatusText);
        Assert.False(h.Connection.Closed);
    }

    [Fact]
    public void A_view_that_throws_on_Connection_lost_does_not_stop_the_reconnect()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        bool thrown = false;
        h.View.OnStatus = (_, text) =>
        {
            if (!thrown && text.StartsWith("Connection lost"))
            {
                thrown = true;
                throw new InvalidOperationException("view broke");
            }
        };
        h.Start();
        h.AnswerDiscovery();
        h.Connection.Drop("connection refused");
        h.Run();
        Assert.True(thrown);
        Assert.True(h.Log.Has("view broke"));
        int queries = h.Udp.Sent.Count;
        h.Advance(2);
        Assert.Equal(queries + 1, h.Udp.Sent.Count);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void A_view_that_throws_on_Apple_TV_not_found_does_not_stop_the_retry()
    {
        var h = new ControllerHarness(deviceName: "Nowhere", savedCredentials: ValidCreds);
        bool thrown = false;
        h.View.OnStatus = (_, text) =>
        {
            if (!thrown && text == "Apple TV not found")
            {
                thrown = true;
                throw new InvalidOperationException("view broke");
            }
        };
        h.Start();
        h.Advance(6); // t = 6.5: not found
        Assert.True(thrown);
        Assert.Equal(4, h.Udp.Sent.Count);
        h.Advance(15); // t = 21.5: discovery again
        Assert.Equal(5, h.Udp.Sent.Count);
        Assert.Equal("Discovering…", h.View.StatusText);
    }

    [Fact]
    public void Stop_during_pairing_then_Start_connects_from_saved_credentials()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.Controller.Stop();
        h.Run();
        h.Start();
        Assert.Equal("Discovering…", h.View.StatusText);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Start_after_an_interrupted_pairing_and_Stop_connects()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.AnswerDiscovery();
        h.Accept();
        h.Connection.Drop("reset");
        h.Run();
        Assert.Equal("Pairing interrupted; press Pair to try again", h.View.StatusText);
        h.Controller.Stop();
        h.Run();
        h.Start();
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void A_startup_request_that_times_out_reconnects()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        h.Peer.Responders["_sessionStart"] = _ => null;
        h.Pump();
        Assert.Equal("Connecting…", h.View.StatusText);
        h.Advance(9.9);
        Assert.Equal("Connecting…", h.View.StatusText);
        h.Advance(0.1);
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.True(h.Log.Has("_sessionStart timed out"));
    }

    [Fact]
    public void Optional_startup_requests_may_fail()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept();
        var peer = h.Peer;
        peer.Responders["_tiStart"] = _ => null;
        h.Pump();
        var request = peer.Named("_tiStart").Single();
        h.Connection.Deliver(peer.ReplyFrame(request, new OpackDict(), "not supported"));
        h.Run();
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.Log.Has("_tiStart not supported: not supported"));
    }

    [Fact]
    public void A_pending_retry_does_not_cut_off_a_pairing_started_meanwhile()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        h.Start();
        h.AnswerDiscovery();
        h.Connection.Drop("connection refused");
        h.Run();
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);

        h.Controller.Pair();
        h.Run();
        h.Advance(2); // the retry was due now; it belongs to the old connection
        h.AnswerDiscovery();
        Assert.Equal("Pairing… starting", h.View.StatusText);
        var c = h.Accept();
        Assert.Equal(FrameType.PsStart, FirstFrame(c).Type);
    }

    [Fact]
    public void Stop_with_a_retry_pending_stays_stopped()
    {
        var h = Connected();
        h.Connection.Drop("Apple TV off");
        h.Run();
        h.Controller.Stop();
        h.Run();
        int queries = h.Udp.Sent.Count;
        h.Advance(120);
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
    }

    [Fact]
    public void Stop_closes_the_connection_and_ignores_late_timers()
    {
        var h = Connected();
        h.Controller.Stop();
        h.Run();
        Assert.True(h.Connection.Closed);
        Assert.False(h.View.IsConnected);
        int queries = h.Udp.Sent.Count;
        h.Advance(120);
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Single(h.Tcp.Connections);
    }

    // ---------------------------------------------------------------- review focus

    [Fact]
    public void Key_presses_from_eight_threads_keep_frames_in_counter_order()
    {
        var log = new ListLog();
        using var scheduler = new SerialScheduler(log);
        var atv = new LoopbackAppleTv(scheduler);
        var view = new RecordingView();
        var files = new MemoryFileStore();
        files.Files["Living_Room.txt"] = FakeAppleTvSide.Creds().Format();
        var controller = new AppleTvController(new ControllerOptions { DeviceName = "Living Room" }, new PlatformServices
        {
            Scheduler = scheduler, Tcp = atv, Udp = atv, Files = files, Log = log, Random = new SecureRandomSource(),
        }, view);
        controller.Start();
        Assert.True(SpinWait.SpinUntil(() => view.IsConnected, TimeSpan.FromSeconds(20)), "connected");

        var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                controller.Key(RemoteKey.Up, true);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        var peer = atv.Peer;
        Assert.True(SpinWait.SpinUntil(() => peer.Named("_hidC").Count >= 400 || peer.Error != null, TimeSpan.FromSeconds(20)));
        Assert.Null(peer.Error); // every frame decrypted with the next counter
        Assert.Equal(400, peer.Named("_hidC").Count);
        Assert.True(view.IsConnected);
    }

    [Fact]
    public void Refused_connection_retries_with_backoff_2_4_8_30()
    {
        var h = new ControllerHarness(savedCredentials: ValidCreds);
        h.Start();
        foreach (int delay in new[] { 2, 4, 8, 30, 30 })
        {
            h.AnswerDiscovery();
            h.Connection.Drop("connection refused");
            h.Run();
            Assert.Equal($"Connection lost, retrying in {delay}s", h.View.StatusText);
            Assert.Equal(StatusCode.Fault, h.View.StatusCode);
            int queries = h.Udp.Sent.Count;
            h.Advance(delay - 0.1);
            Assert.Equal(queries, h.Udp.Sent.Count);
            h.Advance(0.1);
            Assert.Equal(queries + 1, h.Udp.Sent.Count);
            Assert.Equal("Discovering…", h.View.StatusText);
        }
        Assert.Equal(5, h.Tcp.Connections.Count);
        Assert.All(h.Tcp.Connections, c => Assert.True(c.Closed));
    }

    [Fact]
    public void Reconnect_uses_the_port_from_fresh_discovery()
    {
        var h = Connected();
        Assert.Equal(AtvPort, h.Connection.Port);
        h.Connection.Drop("Apple TV rebooted");
        h.Run();
        h.Advance(2);
        h.AnswerDiscovery(LivingRoomResponse(49437));
        Assert.Equal(2, h.Tcp.Connections.Count);
        Assert.Equal(AtvIp, h.Connection.Host);
        Assert.Equal(49437, h.Connection.Port);
        h.Accept();
        h.Pump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Failing_file_store_is_logged_and_pairing_still_connects()
    {
        var h = new ControllerHarness();
        h.Files.FailReads = true;
        h.Files.FailWrites = true;
        h.Start();
        Assert.Equal("Not paired", h.View.StatusText);
        Assert.True(h.Log.Has("file read failed"));

        h.PairAndConnect();
        Assert.True(h.Log.Has("credential file write failed"));
        Assert.Empty(h.Files.Files);
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.View.IsConnected);
        Assert.NotEmpty(h.View.CredentialsShown);
    }

    [Fact]
    public void Pin_entered_before_M2_is_used_when_M2_arrives()
    {
        var h = new ControllerHarness();
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.AnswerDiscovery();
        h.Accept(); // PS_Start written; the Apple TV has not answered yet
        h.Controller.SubmitPin(" 1234 ");
        h.Run();
        Assert.Equal("Pairing… starting", h.View.StatusText);
        Assert.Single(h.Connection.Written);

        var pairingPeer = h.Peer;
        h.Pump(); // M2 arrives: the held PIN goes out with M3
        Assert.True(pairingPeer.Side.PinAccepted);
        Assert.Contains("Pairing… working (about 5 s)", h.View.StatusHistory);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void A_pair_verify_reply_that_never_comes_times_out_and_retries()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.AnswerDiscovery();
        h.Accept(); // M1 written, no M2 delivered
        Assert.Equal("Connecting…", h.View.StatusText);
        h.Advance(9.9);
        Assert.Equal("Connecting…", h.View.StatusText);
        h.Advance(0.1);
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
        Assert.True(h.Log.Has("pair-verify timed out"));
        int before = h.Udp.Sent.Count;
        h.Advance(2);
        Assert.Equal(before + 1, h.Udp.Sent.Count);
    }

    private static void Reconnect(ControllerHarness h, double afterSeconds)
    {
        h.Advance(afterSeconds);
        h.AnswerDiscovery();
        h.Accept();
        h.Pump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Quick_drops_back_off_and_a_stable_session_resets_the_backoff()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);

        foreach (var delay in new[] { 2, 4, 8, 30 })
        {
            h.Connection.Drop("closed by peer");
            h.Run();
            Assert.Equal("Connection lost, retrying in " + delay + "s", h.View.StatusText);
            Reconnect(h, delay);
        }
        Assert.True(h.Log.Has("within 30 s of connecting"));

        h.Advance(31);
        h.Connection.Drop("closed by peer");
        h.Run();
        Assert.Equal("Connection lost, retrying in 2s", h.View.StatusText);
    }

    // ---------------------------------------------------------------- after a pairing without new credentials

    /// <summary>Started from credentials the fake Apple TV accepts, then Pair pressed and the PIN asked for.</summary>
    private static ControllerHarness PairingWithSavedCredentials()
    {
        var h = new ControllerHarness(savedCredentials: FakeAppleTvSide.Creds().Format());
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter the PIN shown on the TV", h.View.StatusText);
        return h;
    }

    /// <summary>The fallback is due: a fresh discovery, then pair-verify with the saved credentials.</summary>
    private static void FallBackAndConnect(ControllerHarness h, string errorText)
    {
        string saved = FakeAppleTvSide.Creds().Format();
        int connections = h.Tcp.Connections.Count;
        int history = h.View.StatusHistory.Count;
        h.Advance(29.9);
        Assert.Equal(errorText, h.View.StatusText);
        Assert.Equal(connections, h.Tcp.Connections.Count);
        h.Advance(0.1);
        Assert.Equal("Discovering…", h.View.StatusText);
        h.DiscoverConnectAndPump();
        var after = h.View.StatusHistory.Skip(history).ToList();
        Assert.Contains("Connecting…", after);
        Assert.Equal("Connected", h.View.StatusText);
        Assert.Equal(connections + 1, h.Tcp.Connections.Count);
        Assert.True(h.Peer.Verified);
        Assert.Equal(saved, h.Files.Files["Living_Room.txt"]);
        Assert.Equal(saved, h.View.CredentialsShown);
    }

    [Fact]
    public void Wrong_pin_with_saved_credentials_reconnects_after_30_s()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), AppleTvController.PairingFallbackDelay);
        var h = PairingWithSavedCredentials();
        var pairingPeer = h.Peer;
        h.Controller.SubmitPin("9999");
        h.Pump();
        Assert.False(pairingPeer.Side.PinAccepted);
        Assert.Equal("Wrong PIN", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.True(h.Connection.Closed);
        FallBackAndConnect(h, "Wrong PIN");
    }

    [Fact]
    public void Interrupted_pairing_with_saved_credentials_reconnects_after_30_s()
    {
        var h = PairingWithSavedCredentials();
        h.Connection.Drop("reset");
        h.Run();
        Assert.Equal("Pairing interrupted; press Pair to try again", h.View.StatusText);
        FallBackAndConnect(h, "Pairing interrupted; press Pair to try again");
    }

    [Fact]
    public void Failed_pairing_without_saved_credentials_stays_put()
    {
        var h = new ControllerHarness();
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        h.Controller.SubmitPin("9999");
        h.Pump();
        Assert.False(h.Peer.Side.PinAccepted);
        Assert.Equal("Wrong PIN", h.View.StatusText);
        int queries = h.Udp.Sent.Count;
        int written = h.Connection.Written.Count;
        h.Advance(60);
        Assert.Equal("Wrong PIN", h.View.StatusText);
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Single(h.Tcp.Connections);
        Assert.Equal(written, h.Connection.Written.Count);
    }

    [Fact]
    public void No_M2_within_15_s_fails_the_pairing()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), AppleTvController.PairingStepTimeout);
        var h = new ControllerHarness();
        h.Start();
        h.Controller.Pair();
        h.Run();
        h.AnswerDiscovery();
        var c = h.Accept(); // PS_Start written; no M2 comes back
        Assert.Equal(FrameType.PsStart, FirstFrame(c).Type);
        h.Advance(14.9);
        Assert.Equal("Pairing… starting", h.View.StatusText);
        Assert.False(c.Closed);
        h.Advance(0.1);
        Assert.Equal("Pairing failed: timed out", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.True(c.Closed);
        int queries = h.Udp.Sent.Count;
        h.Advance(60); // nothing saved to fall back to
        Assert.Equal("Pairing failed: timed out", h.View.StatusText);
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Single(h.Tcp.Connections);
    }

    [Fact]
    public void No_PIN_within_5_minutes_fails_the_pairing()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), AppleTvController.PinTimeout);
        var h = PairingWithSavedCredentials();
        var pairing = h.Connection;
        Assert.True(h.View.PinNeededShown);
        h.Controller.SubmitPin("12"); // not a PIN: still waiting
        h.Advance(299.9);
        Assert.Equal("Pairing… enter the PIN shown on the TV", h.View.StatusText);
        Assert.False(pairing.Closed);
        h.Advance(0.1);
        Assert.Equal("Pairing failed: timed out", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.False(h.View.PinNeededShown);
        Assert.True(pairing.Closed);
        FallBackAndConnect(h, "Pairing failed: timed out");
    }

    [Fact]
    public void No_M4_within_15_s_after_the_PIN_fails_the_pairing()
    {
        var h = PairingWithSavedCredentials();
        var peer = h.Peer;
        var pairing = h.Connection;
        peer.HoldSetupStates.Add(3); // M3 arrives; M4 never comes back
        h.Controller.SubmitPin("1234");
        h.Pump();
        Assert.True(peer.Side.PinAccepted);
        Assert.Equal("Pairing… working (about 5 s)", h.View.StatusText);
        h.Advance(14.9);
        Assert.Equal("Pairing… working (about 5 s)", h.View.StatusText);
        Assert.False(pairing.Closed);
        h.Advance(0.1);
        Assert.Equal("Pairing failed: timed out", h.View.StatusText);
        Assert.Equal(StatusCode.Fault, h.View.StatusCode);
        Assert.True(pairing.Closed);
        FallBackAndConnect(h, "Pairing failed: timed out");
    }

    [Fact]
    public void No_M6_within_15_s_after_M5_fails_the_pairing()
    {
        var h = PairingWithSavedCredentials();
        var peer = h.Peer;
        var pairing = h.Connection;
        peer.HoldSetupStates.Add(3);
        peer.HoldSetupStates.Add(5);
        h.Controller.SubmitPin("1234");
        h.Pump();
        h.Advance(10);
        pairing.Deliver(peer.Held.Dequeue()); // M4, 10 s late: M5 goes out, M6 never comes back
        h.Pump();
        Assert.True(peer.Side.ClientSetupSignatureValid);
        h.Advance(5); // 15 s after M3: that wait is over
        Assert.Equal("Pairing… working (about 5 s)", h.View.StatusText);
        h.Advance(9.9);
        Assert.Equal("Pairing… working (about 5 s)", h.View.StatusText);
        Assert.False(pairing.Closed);
        h.Advance(0.1); // 15 s after M5
        Assert.Equal("Pairing failed: timed out", h.View.StatusText);
        Assert.True(pairing.Closed);
        FallBackAndConnect(h, "Pairing failed: timed out"); // the old credentials, unchanged
    }

    [Fact]
    public void Slow_but_timely_pairing_replies_are_not_timed_out()
    {
        var h = PairingWithSavedCredentials();
        var peer = h.Peer;
        var pairing = h.Connection;
        peer.HoldSetupStates.Add(3);
        peer.HoldSetupStates.Add(5);
        h.Controller.SubmitPin("1234");
        h.Pump();
        h.Advance(14.9);
        pairing.Deliver(peer.Held.Dequeue()); // M4
        h.Pump();
        h.Advance(14.9);
        pairing.Deliver(peer.Held.Dequeue()); // M6
        h.Pump();
        Assert.Equal("Discovering…", h.View.StatusText);
        Assert.Equal(peer.Side.ClientPairingId, Credentials.Parse(h.Files.Files["Living_Room.txt"]).ClientId);
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
        h.Advance(60);
        Assert.Equal("Connected", h.View.StatusText);
        Assert.DoesNotContain("Pairing failed: timed out", h.View.StatusHistory);
        Assert.Equal(2, h.Tcp.Connections.Count);
    }

    [Fact]
    public void Pair_pressed_during_the_fallback_wait_cancels_it()
    {
        var h = PairingWithSavedCredentials();
        h.Controller.SubmitPin("9999");
        h.Pump();
        Assert.Equal("Wrong PIN", h.View.StatusText);
        h.Advance(10);

        h.Controller.Pair();
        h.Run();
        h.DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter the PIN shown on the TV", h.View.StatusText);
        var pairing = h.Connection;
        int queries = h.Udp.Sent.Count;
        h.Advance(60); // past the first fallback's due time
        Assert.Equal("Pairing… enter the PIN shown on the TV", h.View.StatusText);
        Assert.Same(pairing, h.Connection);
        Assert.False(pairing.Closed);
        Assert.Equal(queries, h.Udp.Sent.Count);

        // The new pairing still completes and connects.
        h.Controller.SubmitPin("1234");
        h.Pump();
        h.DiscoverConnectAndPump();
        Assert.Equal("Connected", h.View.StatusText);
    }

    [Fact]
    public void Unpair_or_Stop_during_the_fallback_wait_cancels_it()
    {
        foreach (bool unpair in new[] { true, false })
        {
            var h = PairingWithSavedCredentials();
            h.Controller.SubmitPin("9999");
            h.Pump();
            Assert.Equal("Wrong PIN", h.View.StatusText);
            h.Advance(10);
            if (unpair) h.Controller.Unpair();
            else h.Controller.Stop();
            h.Run();
            int statuses = h.View.StatusHistory.Count;
            int queries = h.Udp.Sent.Count;
            h.Advance(60);
            Assert.Equal(statuses, h.View.StatusHistory.Count);
            Assert.Equal(queries, h.Udp.Sent.Count);
            Assert.Single(h.Tcp.Connections);
        }
    }

    [Fact]
    public void Invalid_credentials_pasted_during_the_fallback_wait_cancel_it()
    {
        var h = PairingWithSavedCredentials();
        h.Controller.SubmitPin("9999");
        h.Pump();
        h.Advance(10);
        h.Controller.SetCredentials("not-a-credential");
        h.Run();
        Assert.Equal("Credentials invalid", h.View.StatusText);
        int statuses = h.View.StatusHistory.Count;
        int queries = h.Udp.Sent.Count;
        h.Advance(60);
        Assert.Equal(statuses, h.View.StatusHistory.Count); // no reconnect attempt shown
        Assert.Equal(queries, h.Udp.Sent.Count);
        Assert.Single(h.Tcp.Connections);
    }
}
