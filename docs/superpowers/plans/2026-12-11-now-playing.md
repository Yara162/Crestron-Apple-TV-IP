# Now Playing over AirPlay 2 (two-step pairing) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With Now Playing on, the controller pairs in two steps (PIN 1 of 2 for Companion, PIN 2 of 2 for AirPlay), keeps an AirPlay 2 session beside Companion, and reports what is playing: app, title, artist, album, genre, state, position and duration with seek, repeat and shuffle, plus transport commands. A pairing that ends without new credentials falls back to the saved ones.

**Architecture:** This is a port of Q-SYS 1.3.0's AirPlay layer:
- `src/airplay/hap.lua`, `datastream.lua`, `http.lua`, `mrp.lua`, `connection.lua`
- `src/plugin/nowplaying.lua`
- the `airplay` option of `src/companion/pairing.lua`

It follows the same Core rules as Phase 2: no Crestron references, all controller state on the scheduler thread, every view call through `ToView`, stale callbacks dropped by generation. The AirPlay session (`AirPlayConnection`) owns up to three TCP links: control, events and data. It talks to the controller through callbacks on the scheduler thread. This phase runs before the SIMPL+ module (originally Phase 3) at the owner's request, so the module later wraps a controller that already has Now Playing.

**Tech Stack:** C# 12 / `netstandard2.0` (Core), xUnit on `net8.0` + `net472`, BouncyCastle 2.7.0, Python fake Apple TV (`tests/e2e/fake_atv.py`, already has an AirPlay receiver).

**Spec:** `docs/superpowers/specs/2026-12-11-crestron-port-design.md` (Goals: Now Playing; join list "Now Playing"). Q-SYS's own plan for this feature, which Q-SYS 1.3.0 was built from and confirmed on hardware: `C:\Claude\Q-SYS-Apple-TV-IP\docs\superpowers\plans\2026-12-08-now-playing-1.3.md`. Its Global Constraints hold every wire constant (HAP framing, HKDF salts and infos, HTTP and RTSP headers and bodies, data stream frame layout, MRP field numbers, position formula), and this plan uses them verbatim. Phase 2 carry-over: `docs/superpowers/notes/2026-12-11-phase2-carryover.md`.

**Source being ported:** `C:\Claude\Q-SYS-Apple-TV-IP` at `v1.3.0`. To port means: same behaviour, constants, texts, message shapes and error cases as the named Lua file, with its tests ported case by case. Skip the Q-SYS execution-cap cases.

## Global Constraints

- All Phase 2 constraints still hold: `netstandard2.0`, no Crestron references, `FormatException` from decoders, the status texts and codes, the timings, the storage key rule, tests on `net8.0` and `net472`.
- **Wire constants** are verbatim from the Global Constraints of the Q-SYS plan named under Spec. The one change: the pairing display name, and the `name` in RTSP `SETUP` and MRP `DEVICE_INFO`, is `Apple TV to Crestron IP Plugin`.
- **AirPlay port:** 7000 (`ControllerOptions.AirPlayPort`, default 7000, settable for tests). The feedback interval is 2 s and the request timeout 10 s.
- **AirPlay credentials** use the same pyatv string format as Companion's and are saved in `<key>-airplay.txt` next to `<key>.txt`.
- **Pairing status texts** with Now Playing on. Each keeps the "…" character:
  - `Pairing… enter PIN 1 of 2 shown on the TV`
  - `Pairing… starting step 2 of 2`
  - `Pairing… enter PIN 2 of 2 shown on the TV`
  - `Pairing… working, step 2 of 2 (about 5 s)`

  With Now Playing off, pairing is exactly as in Phase 2.
- **Now Playing status texts**, ported from `nowplaying.lua`:
  - `Connected`
  - `Connecting…`
  - `Lost, retrying in {n}s` (backoff 2, 4, 8, 30)
  - `Pair required`
  - `Pair to enable Now Playing`
  - `Waiting for the remote connection`
  - `Waiting for the Apple TV`
  - `AirPlay credentials invalid`
  - `Pairing failed: <reason>`
- **Display texts:**
  - state `Playing`, `Paused`, `Stopped`, `Loading`, `Seeking`; `Idle` for an app with no state; `""` when nothing is known
  - repeat `Off`, `One`, `All`
  - shuffle `Off`, `Albums`, `Songs`
  - clock `m:ss`, or `h:mm:ss` from one hour, rounded to the nearest second; `""` when unknown
- **Join-list scales** (spec, Now Playing table):
  - `NP_Progress` and `NP_Seek_Progress` run 0–65535 over the duration;
  - `NP_Position` and `NP_Duration` are whole seconds;
  - `NP_Repeat_State` is 0 off, 1 one, 2 all;
  - `NP_Shuffle_On` is on for any shuffle mode other than Off.
- **Fallback after a pairing without new credentials** (owner's decision, Dec 11, 2026; carry-over item I3):
  - **When it applies:** a pairing ends with `Wrong PIN`, `Pairing interrupted…`, `Pairing failed…`, a pairing-step timeout, or the PIN never typed, and valid Companion credentials are saved.
  - **What happens:** 30 s later the controller reconnects with them. The error text stays readable until then.
  - **Timeouts:** pair-setup M2 (and the AirPlay equivalent) 15 s after the request; the PIN wait 5 minutes. A timeout ends the pairing as `Pairing failed: timed out`.
- Commit after every task on branch `now-playing`, with messages ending in the Co-Authored-By line of the model that wrote the commit. Push the branch to `github` and `forgejo`, retrying Forgejo once on an authentication failure.

## Review Focus

1. **The AirPlay link drops while Companion stays up.** Now Playing shows `Lost, retrying in {n}s` and reconnects with its own backoff, while the remote keys keep working. A Companion drop closes AirPlay too, and it restarts after Companion is `Connected`. Task 7 adds `Airplay_drop_keeps_the_remote_working_and_reconnects`.
2. **An app with no metadata, or switching apps.** Netflix sends only a play state. Fields go blank, not stale from the previous app, and the position stops advancing. Task 5 adds `Switching_to_an_app_without_metadata_blanks_the_fields`.
3. **Seeking where it isn't allowed, or with nothing playing.** The seek is dropped and logged, and no command is sent. Task 7 adds `Seek_is_dropped_when_the_app_does_not_allow_it`.
4. **Large, split and back-to-back frames.** A 6 KB `SET_STATE` arrives split across TCP reads at every offset, and two frames can arrive in one read. Task 3 adds `Data_frames_split_at_every_offset_decode_in_order`.
5. **Two-step pairing interrupted at step 2.** The Companion pairing from step 1 is kept and connects, and Now Playing reads `Pairing failed: …`. Task 7 adds `Step_two_failure_keeps_the_remote_paired_and_connected`.

---

### Task 1: Reconnect after a pairing without new credentials, and pairing timeouts

**Files:**
- Modify: `src/AppleTvIp.Core/Controller/AppleTvController.Pairing.cs` (and `AppleTvController.cs` where pairing ends)
- Test: `tests/AppleTvIp.Core.Tests/Controller/ControllerConnectionTests.cs`

**Interfaces:**
- Consumes: the Phase 2 controller (`EndPairing`, `PairFail`, `ConnectNow`, `After`, `RequestTimeout`).
- Produces: `internal static readonly TimeSpan PairingFallbackDelay = 30 s`, `PairingStepTimeout = 15 s` and `PinTimeout = 5 min` on `AppleTvController` (internal, so tests can name them). Task 7 reuses the same fallback after a failure at step 2.

- [ ] **Step 1: Write the failing tests:**
  - `Wrong_pin_with_saved_credentials_reconnects_after_30_s`: Status shows `Wrong PIN` until 30 s, then `Connecting…`, then `Connected` with the old credentials.
  - `Interrupted_pairing_with_saved_credentials_reconnects_after_30_s`
  - `Failed_pairing_without_saved_credentials_stays_put`: still `Wrong PIN` after 60 s, and nothing is sent.
  - `No_M2_within_15_s_fails_the_pairing`: shows `Pairing failed: timed out`.
  - `No_PIN_within_5_minutes_fails_the_pairing`
  - `Pair_pressed_during_the_fallback_wait_cancels_it`
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~ControllerConnectionTests"`. Expected: the new tests FAIL.
- [ ] **Step 3:** Implement. The fallback timer is generation-scoped and only fires while the state is Idle. A new Pair, Unpair, SetCredentials or Stop cancels it.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Create branch `now-playing` from `main`. Commit (`feat(controller): fall back to saved credentials after a failed pairing`), push.

### Task 2: AirPlay mode for pairing, and the local address of a TCP connection

**Files:**
- Modify: `src/AppleTvIp.Core/Companion/PairSetup.cs`, `PairVerify.cs` (and `PairingMessages` in `PairingException.cs`)
- Modify: `src/AppleTvIp.Core/Platform/Interfaces.cs`, `SocketTcpConnector.cs`, `tests/AppleTvIp.Core.Tests/Fakes/FakeTcpConnector.cs`
- Test: `tests/AppleTvIp.Core.Tests/Companion/PairingTests.cs`, `tests/AppleTvIp.Core.Tests/Platform/SocketTests.cs`

**Interfaces:**
- Produces:
  - `public PairSetup(IRandomSource random, bool airplay)` and `public PairVerify(Credentials creds, IRandomSource random, bool airplay)`. The existing constructors mean `airplay: false`.
  - In AirPlay mode, `M1`, `M3` and `M5` return the raw TLV8 body (no frame, no OPACK). `OnM2`, `OnM4` and `OnM6` take the raw TLV8 body as `byte[]` through new overloads: `void OnM2(byte[] tlv)`, `void OnM4(byte[] tlv)`, `Credentials OnM6(byte[] tlv)` on `PairSetup`; `byte[] OnM2(byte[] tlv)` and `void OnM4(byte[] tlv)` on `PairVerify`.
  - `public byte[][] Derive(string salt, string outInfo, string inInfo)` on `PairVerify` returns `{ outKey, inKey }`. This is HKDF-SHA512 over the verify shared secret (pyatv `verify2`). It is valid after `OnM2` in AirPlay mode.
  - `ITcpConnection.LocalAddress` (`string`, the local IP of the connected socket, or `null` before `OnConnected`). It is needed for the RTSP URI. `FakeTcpConnection.LocalAddress` defaults to `"10.0.2.89"`.
- Ports the two AirPlay cases of `tests/test_pairing.lua`: M1 is a raw TLV body (method 0, state 1), and pair-verify sends raw TLV and derives pyatv's channel keys.

- [ ] **Step 1: Write the failing tests:** the two ported cases; `Airplay_M5_names_the_plugin` (the M5 name TLV is `Apple TV to Crestron IP Plugin`); and `Tcp_reports_its_local_address_after_connect` (loopback, `"127.0.0.1"`).
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~PairingTests|FullyQualifiedName~SocketTests"`. Expected: build failure.
- [ ] **Step 3:** Implement as the `airplay` option of `src/companion/pairing.lua`.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(companion): AirPlay pairing mode; local address on TCP connections`), push.

### Task 3: HAP framing and data stream frames

**Files:**
- Create: `src/AppleTvIp.Core/AirPlay/Hap.cs`, `src/AppleTvIp.Core/AirPlay/DataStream.cs`
- Test: `tests/AppleTvIp.Core.Tests/AirPlay/HapTests.cs`, `tests/AppleTvIp.Core.Tests/AirPlay/DataStreamTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class Hap`:
    - `Hap(byte[] outKey, byte[] inKey)`
    - `byte[] Seal(byte[] plain)`: blocks of at most 1024 bytes
    - `byte[] Receive(byte[] bytes)`: buffers, then returns the plaintext of every complete block, `byte[0]` if none is complete. It throws `FormatException("hap: block failed authentication")` on a bad tag.
    - `int Buffered`
  - `public sealed class DataFrame { public string Type, Command; public ulong Seqno; public byte[] Payload; }`
  - `public static class DataStream`:
    - `byte[] EncodeSync(ulong seqno, IList<byte[]> protobufs)`
    - `byte[] EncodeReply(ulong seqno)`
    - `List<byte[]> Protobufs(byte[] payload)`
  - `public sealed class DataStreamReader { void Push(byte[] plain); bool TryNext(out DataFrame frame); }`
- Ports `tests/test_airplay_framing.lua`: the captured incoming and outgoing blocks (keys and frames copied as literals); 1024-byte splitting like pyatv; partial-block buffering with counters kept in order; a tampered block; `encode_sync`/`encode_reply` against `datastream.json`; the reader on every `datastream.json` frame. Skip the cap case.

- [ ] **Step 1: Write the failing tests:** the ported cases, plus `Data_frames_split_at_every_offset_decode_in_order`. Two `datastream.json` frames joined into one stream are pushed through `Hap` then `DataStreamReader` with a split at every offset, and both come out in order with their seqnos.
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~AirPlay"`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/airplay/hap.lua` and `src/airplay/datastream.lua`. `Seqno` is `ulong`, because the `sync2` vector is above 2^63.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(airplay): HAP framing and data stream frames`), push.

### Task 4: HTTP/RTSP messages

**Files:**
- Create: `src/AppleTvIp.Core/AirPlay/Http.cs`
- Test: `tests/AppleTvIp.Core.Tests/AirPlay/HttpTests.cs`

**Interfaces:**
- Produces:
  - `public static class Http`:
    - `const string UserAgent = "AirPlay/550.10"`
    - `byte[] Request(string method, string uri, string protocol, IList<KeyValuePair<string,string>> headers, byte[] body)`
    - `byte[] Response(string protocol, int code, string reason, IList<KeyValuePair<string,string>> headers)`
  - `public sealed class HttpMessage { public string Start, Protocol, Reason, Method, Path; public int Code; public Dictionary<string,string> Headers; public byte[] Body; }`. Header names are lower-case.
  - `public sealed class HttpParser { void Push(byte[] bytes); bool TryNext(out HttpMessage message); }`. It throws `FormatException` on a bad first line, and caps `Content-Length` at 1 MB.
- Ports `tests/test_airplay_http.lua` case by case.

- [ ] **Step 1: Write the failing tests** (the five ported cases, plus `Oversized_content_length_throws`).
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~HttpTests"`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/airplay/http.lua`.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(airplay): HTTP and RTSP messages`), push.

### Task 5: MRP messages and the now-playing model

**Files:**
- Create: `src/AppleTvIp.Core/AirPlay/Mrp.cs`, `src/AppleTvIp.Core/AirPlay/PlayerState.cs`, `src/AppleTvIp.Core/AirPlay/NowPlaying.cs`
- Test: `tests/AppleTvIp.Core.Tests/AirPlay/MrpTests.cs`

**Interfaces:**
- Consumes: `Protobuf` (Phase 1).
- Produces:
  - `public static class Mrp`:
    - type, command, state, repeat and shuffle constants as in `mrp.lua` (`Cmd.Toggle = 3, Next = 5, Previous = 6, Seek = 45, ChangeRepeat = 46, ChangeShuffle = 47`; `Repeat.Off/One/All = 1/2/3`; `Shuffle.Off/Albums/Songs = 1/2/3`)
    - `CocoaEpoch = 978307200`
    - `string Uuid(IRandomSource random)`
    - builders, each with an optional `string msgUid` for tests:
      - `byte[] DeviceInfo(string name, string deviceUid, string msgUid = null, string identifier = null)`
      - `byte[] SetConnectionState(string msgUid = null)`
      - `byte[] ClientUpdatesConfig(string msgUid = null, string identifier = null)`
      - `byte[] Command(int cmd, IList<ProtoItem> options = null, string msgUid = null)`
      - `byte[] Seek(double seconds, string msgUid = null)`
      - `byte[] SetRepeat(int mode, string msgUid = null)`
      - `byte[] SetShuffle(int mode, string msgUid = null)`
    - `int? TypeOf(byte[] raw)`
    - `double? Position(NowPlaying np, double nowUnix)`
  - `public sealed class PlayerState { bool Handle(byte[] raw); NowPlaying Current(); }`, porting pyatv's `PlayerStateManager` rules as `mrp.lua` does.
  - `public sealed class NowPlaying`:
    - `public string App, Bundle, Title, Artist, Album, Genre, Series;`
    - `public int? State, RepeatMode, ShuffleMode;`
    - `public double? Duration, Elapsed, Timestamp, Rate;`
    - `public bool CanToggle, CanNext, CanPrevious, CanSeek, CanRepeat, CanShuffle;`
- Ports `tests/test_mrp.lua` against `protobuf.json` and `mrp_capture.json`, whose `expect` objects give the model after each message. The `DeviceInfo` vector carries the Q-SYS name "The Q-SYS IP Plugin", so that one test passes the name explicitly. Skip the cap cases.

- [ ] **Step 1: Write the failing tests:**
  - the ported cases. For `mrp_capture.json`, check every message's `expect` against `Current()`: app, bundle, state, title, artist, album, genre, series, duration, elapsed, timestamp, rate, repeat_mode, shuffle_mode, and the `can` flags.
  - `Switching_to_an_app_without_metadata_blanks_the_fields`: after the Music steps, a `SET_NOW_PLAYING_CLIENT` for an app that sends only a play state (built with the `Mrp`/`Protobuf` encoders) leaves title, artist, album, duration and position null.
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~MrpTests"`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/airplay/mrp.lua`.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(airplay): MRP messages and the now-playing model`), push.

### Task 6: The AirPlay session

**Files:**
- Create: `src/AppleTvIp.Core/AirPlay/AirPlayConnection.cs`
- Test: `tests/AppleTvIp.Core.Tests/AirPlay/AirPlayConnectionTests.cs`

**Interfaces:**
- Consumes: Tasks 2–5; `PlatformServices` (scheduler, TCP, random, log).
- Produces: `public sealed class AirPlayConnection`, a port of `src/airplay/connection.lua`:
  - `public AirPlayConnection(AirPlayOptions options, PlatformServices platform, IAirPlayEvents events)`
  - `public sealed class AirPlayOptions { public string Ip; public int Port = 7000; public string Name; }`. The local IP comes from `ITcpConnection.LocalAddress` of the control link.
  - `public interface IAirPlayEvents`, called on the scheduler thread:
    - `void OnPin()`
    - `void OnPaired(Credentials creds)`
    - `void OnReady()`
    - `void OnNowPlaying(NowPlaying np)`
    - `void OnClosed(string reason, bool retry)`: `retry` is false when only pairing again can help (`Pair required…`)
  - methods, all called on the scheduler thread by the controller:
    - `void Pair()`
    - `bool Pin(string pin)`
    - `void Connect(Credentials creds)`
    - `void Close()`
    - `bool Send(byte[] protobuf)`: true only when ready
  - `AirPlayState State { get; }`, with values `Idle, Pairing, Pin, Paired, Verifying, Setup, Ready, Closed`.
  - The step sequence, the request timeout (10 s), feedback every 2 s, and the RTSP headers and bodies follow the Lua. The generation and close rules follow the Phase 2 controller: after `Close` no event fires.

- [ ] **Step 1: Write the failing tests.** Use the fake TCP connector and a small scripted receiver in the test file that answers over the fake connection.
  - `Pair_sends_pin_start_then_pair_setup_M1_with_the_AirPlay_headers`: `POST /pair-pin-start`, then `/pair-setup` with `X-Apple-HKP: 3`, `User-Agent: AirPlay/320.20` and a raw TLV body.
  - `Connect_verifies_then_switches_the_control_link_to_HAP`: after `/pair-verify` M3 is answered, the next bytes on the control link are a HAP block that decrypts with the `Control-Salt` keys to an RTSP `SETUP` with a binary-plist body containing `name = Apple TV to Crestron IP Plugin`.
  - `A_request_with_no_reply_times_out_and_closes_with_retry`
  - `Pair_required_from_verify_closes_without_retry`
  - `Close_stops_every_link_and_no_event_fires_afterwards`

  The full happy path (event channel, data channel, MRP startup, feedback) runs in Task 8's end-to-end test against the Python receiver, as on Q-SYS.
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~AirPlayConnectionTests"`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/airplay/connection.lua`. HAP, HKDF and MRP work is small, so it runs inline on the scheduler. AirPlay pair-setup M3 (SRP) runs through `IScheduler.RunInBackground`.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(airplay): AirPlay 2 session`), push.

### Task 7: Controller — two-step pairing and Now Playing

**Files:**
- Create: `src/AppleTvIp.Core/Controller/AppleTvController.NowPlaying.cs`, `src/AppleTvIp.Core/Controller/NowPlayingView.cs`
- Modify: `AppleTvController.cs`, `AppleTvController.Pairing.cs`, `IControllerView.cs`, `ControllerOptions.cs`, `tests/.../Fakes/RecordingView.cs`, `tests/.../Controller/ControllerHarness.cs`
- Test: `tests/AppleTvIp.Core.Tests/Controller/ControllerNowPlayingTests.cs`

**Interfaces:**
- Consumes: Task 6 `AirPlayConnection` (its `IAirPlayEvents` implemented privately by the controller); Task 5 `NowPlaying`, `Mrp.Position`.
- Produces:
  - `ControllerOptions.NowPlaying` (`bool`, default `false`) and `ControllerOptions.AirPlayPort` (`int`, default 7000).
  - `public sealed class NowPlayingView`. Its fields are already formatted to the Global Constraints display texts and scales:
    - text: `public string App, Title, Artist, Album, Genre, State, PositionText, DurationText;`
    - state: `public bool Playing;`
    - numbers: `public int Position, Duration, Progress, RepeatState;`
    - flags: `public bool Shuffle, CanSeek;`
  - New `IControllerView` members:
    - `void AirPlayCredentials(string text)`
    - `void NowPlayingConnected(bool on)`
    - `void NowPlayingStatus(string text)`
    - `void NowPlaying(NowPlayingView view)`
  - New controller inputs, each posted onto the scheduler and logged and ignored when Now Playing isn't connected:
    - `void NpPlayPause()`, `void NpNext()`, `void NpPrevious()`: MRP Toggle, Next, Previous
    - `void NpRepeat()`: cycles Off, All, One (as the Lua `NPRepeatButton`)
    - `void NpShuffle()`: toggles Off and Songs
    - `void NpSeek(double seconds)`
    - `void NpSeekProgress(int progress)`: 0–65535 over the duration
    - `void SetAirPlayCredentials(string text)`
  - It ports `src/plugin/nowplaying.lua` and the Now Playing parts of `src/plugin/controller.lua`:
    - two-step pairing (step 2 starts after Companion's credentials are saved; a step 2 failure keeps step 1 and connects, and Now Playing reads `Pairing failed: …`);
    - AirPlay starts when Companion is `Connected` and stops when it drops;
    - its own backoff;
    - the 1 s position timer while playing;
    - `<key>-airplay.txt`;
    - `Unpair` clears both.
  - The Task 1 fallback also covers a step 2 timeout, reconnecting Companion with step 1's new credentials.

- [ ] **Step 1: Write the failing tests** with the harness, a fake AirPlay side driven through `AirPlayConnection`'s events, or a test double for it:
  - `Now_playing_off_pairs_in_one_step_as_before`
  - `Now_playing_on_asks_for_PIN_1_of_2_then_PIN_2_of_2`
  - `Step_two_failure_keeps_the_remote_paired_and_connected`
  - `Without_airplay_credentials_status_reads_Pair_to_enable_Now_Playing`
  - `Airplay_starts_after_the_remote_connects_and_stops_when_it_drops`
  - `Airplay_drop_keeps_the_remote_working_and_reconnects`: `Lost, retrying in 2s`, then `Connected`, while `Key` still reaches the Companion side.
  - `Now_playing_fields_are_formatted`: the Music track gives `Playing`, `2:02` duration, repeat `All`, `RepeatState` 2, `Progress` scaled to 65535.
  - `Position_advances_each_second_while_playing_and_freezes_when_paused`
  - `Seek_is_dropped_when_the_app_does_not_allow_it`
  - `Seek_progress_maps_0_to_65535_onto_the_duration`
  - `Repeat_cycles_and_shuffle_toggles_with_the_mrp_commands`
  - `Unpair_clears_both_credentials`
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~ControllerNowPlayingTests"`. Expected: build failure.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass, including every Phase 2 test unchanged.
- [ ] **Step 5:** Commit (`feat(controller): two-step pairing and Now Playing`), push.

### Task 8: End-to-end Now Playing, CLI, and the Living room Apple TV (needs the owner)

**Files:**
- Modify: `tests/AppleTvIp.Core.Tests/E2E/CompanionE2ETests.cs` (or create `NowPlayingE2ETests.cs` beside it), `tests/AppleTvIp.Core.Tests/E2E/FakeAppleTvRig.cs` (expose the AirPlay port)
- Modify: `tools/AppleTvIp.Cli/Program.cs` (`--now-playing` flag; commands `np`, `np play`, `np next`, `np prev`, `np repeat`, `np shuffle`, `np seek <seconds>`; print `NowPlaying` calls compactly; stop printing the 50 empty `AppSlot` lines at start-up)
- Modify: `spike/README.md` (append the hardware results)

**Interfaces:**
- Consumes: everything above.

- [ ] **Step 1: Write the failing E2E tests,** porting scenarios 6–7 of `tests/e2e/run.lua`:
  - 6:
    - `Pair to enable Now Playing` before pairing;
    - `PIN 1 of 2`, then `PIN 2 of 2` (PIN 1111 both times);
    - both credentials saved;
    - Now Playing `Connected`;
    - title, artist, album, genre and app arrive;
    - `Playing`, `2:02`, repeat and shuffle shown;
    - the position advances from 0:12 to at least 0:14;
    - the fake logs `AP PAIRED`, `AP VERIFIED`, `AP RECORD` and `AP FEEDBACK`;
    - Next changes the title to `Next Song`;
    - Play/Pause gives `Paused`;
    - `NpSeekProgress` reaches `NP SEEK 61.2` at the same fraction as `run.lua`;
    - repeat and shuffle step;
    - `drop-airplay` gives `Lost…` while the remote stays `Connected` and `Key` still reaches the fake;
    - Now Playing reconnects.
  - 7: a new controller connects from both files; Unpair clears both.
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter Category=E2E`. Expected: the new scenarios FAIL before the CLI/rig changes needed, or pass if Tasks 6–7 are complete; record which.
- [ ] **Step 3:** Make the E2E pass, then make the CLI changes. Smoke-test the CLI against the fake with `--now-playing`.
- [ ] **Step 4 (owner):** Run the CLI with `--ip 10.0.5.118 --now-playing`, `unpair`, then `pair`:
  - the owner types PIN 1 and PIN 2 from the Living room TV;
  - play something in Apple Music: title, artist, album, state and position appear and advance;
  - `np seek 30` jumps the track;
  - `np next` changes the track;
  - quit and restart: both pairings are reused with no PIN.
- [ ] **Step 5:** Run `dotnet test AppleTvIp.sln` and `--filter Category=E2E`. Expected: all pass. Commit (`test: Now Playing end to end and on the Living room Apple TV`), push.
