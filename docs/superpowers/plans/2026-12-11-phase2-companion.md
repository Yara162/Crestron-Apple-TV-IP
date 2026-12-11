# Phase 2: Companion Connection — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `AppleTvIp.Core` finds, pairs with and connects to an Apple TV over Companion and drives the remote keys, media controls, keyboard and app slots through a platform-neutral controller. It passes the Q-SYS end-to-end Companion scenarios against the fake Apple TV and pairs with the real Living room Apple TV from this PC.

**Architecture:** Every protocol and controller behaviour lives in Core (`netstandard2.0`, no Crestron references) and talks to the outside only through small platform interfaces: scheduler, TCP, UDP, files, log and random. All controller work runs serialized on the scheduler, the C# counterpart of Q-SYS timer callbacks, so the controller needs no locks. Its public input methods only post onto the scheduler, so Phase 3 can call them from any SIMPL+ thread. Each class ports one Lua module and its tests port that module's tests. Phase 3 wraps the controller for SIMPL+, and Phase 4 adds AirPlay / Now Playing.

**Tech Stack:** C# 12 on `netstandard2.0` (Core) and `net8.0` + `net472` (tests), BouncyCastle 2.7.0, xUnit, `System.Net.Sockets`, Python 3.12 + pyatv 0.18.0 for the fake Apple TV.

**Spec:** `docs/superpowers/specs/2026-12-11-crestron-port-design.md` (build order step 2). Phase 0–1 results: `spike/README.md`.

**Source being ported:** `C:\Claude\Q-SYS-Apple-TV-IP` at `v1.3.0`. To "port" a module means keeping the same behaviour, constants, message shapes, status texts and error cases as the named Lua file. Read its header comment and tests first.

## Global Constraints

- Core targets `netstandard2.0`, references no Crestron assembly, and uses no records, `init` accessors or default interface methods. Tests run on both `net8.0` and `net472`.
- Decoders of network data throw `FormatException`. Protocol failures surface as the Lua error texts (below), never as unhandled exceptions on the scheduler thread.
- The pairing display name, sent in pair-setup M5 and in `_systemInfo` `name`, is exactly `Apple TV to Crestron IP Plugin`.
- Status texts keep the Q-SYS wording, including the "…" character:
  - `Starting…`
  - `Discovering…`
  - `Connecting…`
  - `Connected`
  - `Not paired`
  - `Credentials invalid`
  - `Pair required`
  - `Apple TV not found`
  - `Connection lost, retrying in {n}s`
  - `Pairing… starting`
  - `Pairing… enter the PIN shown on the TV`
  - `Pairing… working (about 5 s)`
  - `Wrong PIN`
  - `Pairing interrupted; press Pair to try again`

  The one change is "about 5 s" in place of Q-SYS's "about 15 s", from the RMC4 measurement.
- Status codes: `Ok 0, Compromised 1, Fault 2, NotPresent 3, Missing 4, Initializing 5`.
- Timings, copied from `src/plugin/controller.lua`:
  - reconnect backoff 2, 4, 8, then 30 s;
  - 4 discovery tries, 1.5 s apart;
  - retry discovery 15 s after "Apple TV not found";
  - request timeout 10 s;
  - skip 10 s;
  - first connect 0.5 s after start.
- Storage file names and formats match Q-SYS: `<key>.txt` holds the credentials and `<key>-apps.txt` the app slots. The key is the IP address, else the device name, else `default`, with characters outside `[A-Za-z0-9_-]` replaced by `_`. The folder comes from `IFileStore` (Phase 3 picks the RMC4 path).
- AirPlay / Now Playing is out of scope (Phase 4). The controller has no Now Playing code yet.
- Commit after every task with Q-SYS-style messages ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`, on branch `phase-2-companion`. Push the branch to `github` and `forgejo` at the end of each task, and retry a Forgejo push once if authentication fails.

## Review Focus

1. **Inputs arriving from several threads at once.** SIMPL+ calls in on its own threads. Two key presses racing could reuse or skip a session nonce counter, and the Apple TV then drops the session for good. Task 8 adds `Key_presses_from_eight_threads_keep_frames_in_counter_order`.
2. **Apple TV off or unreachable.** A refused connection or a dead address must end in the quiet `Apple TV not found` / `Connection lost, retrying in {n}s` cycle, never an exception or a busy loop. Task 8 adds `Refused_connection_retries_with_backoff_2_4_8_30`.
3. **Apple TV rebooted onto a new Companion port.** Every reconnect must rediscover, as the Lua does (the Living room unit uses 49437, not 49153). Task 8 adds `Reconnect_uses_the_port_from_fresh_discovery`.
4. **Storage that fails.** If the credential or app file can't be read or written, the controller logs it and carries on (unpaired, or paired for this run only), never stops. Task 8 adds `Failing_file_store_is_logged_and_pairing_still_connects`.
5. **PIN typed early or untidily.** A PIN entered before the Apple TV shows one is held until M2 arrives (Lua `pin_ready`), and `" 1234 "` is accepted. Task 8 adds `Pin_entered_before_M2_is_used_when_M2_arrives`.

---

### Task 1: Platform interfaces, test fakes and the serial scheduler

**Files:**
- Create: `src/AppleTvIp.Core/Platform/Interfaces.cs`, `src/AppleTvIp.Core/Platform/PlatformServices.cs`, `src/AppleTvIp.Core/Platform/SerialScheduler.cs`, `src/AppleTvIp.Core/Platform/SecureRandomSource.cs`
- Create: `tests/AppleTvIp.Core.Tests/Fakes/ManualScheduler.cs`, `FakeTcpConnector.cs`, `FakeUdpFactory.cs`, `MemoryFileStore.cs`, `ListLog.cs`, `QueueRandom.cs`
- Test: `tests/AppleTvIp.Core.Tests/Platform/SerialSchedulerTests.cs`, `tests/AppleTvIp.Core.Tests/Platform/ManualSchedulerTests.cs`

**Interfaces:**
- Produces (namespace `AppleTvIp.Core.Platform`):
  - `public interface ICancelable { void Cancel(); }`
  - `public interface IScheduler { void Post(Action action); ICancelable After(TimeSpan delay, Action action); void RunInBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed); }`. Posted actions run one at a time in post order, on one logical thread. `After` runs once after the delay on that thread. `RunInBackground` runs `work` off that thread and posts `done` or `failed` back to it. An exception thrown by a posted action is logged and the queue continues.
  - `public interface ITcpHandler { void OnConnected(); void OnData(byte[] data); void OnClosed(string reason); }`. These are called on the scheduler thread. `OnClosed` covers refused, timeout, reset and remote close; `reason` is text for the log.
  - `public interface ITcpConnection { void Write(byte[] data); void Close(); }`. After `Close` no handler call is made.
  - `public interface ITcpConnector { ITcpConnection Connect(string host, int port, ITcpHandler handler); }`
  - `public interface IUdpEndpoint { void Send(string host, int port, byte[] data); void Close(); }`
  - `public interface IUdpFactory { IUdpEndpoint Open(Action<string, byte[]> onReceived); }`. The `onReceived(fromIp, data)` callback runs on the scheduler thread.
  - `public interface IFileStore { string Read(string name); void Write(string name, string text); void Delete(string name); }`. `Read` returns null when the file is missing; failures throw `IOException`.
  - `public interface ILog { void Debug(string message); }`
  - `public interface IRandomSource { byte[] Bytes(int count); }`
  - `public sealed class PlatformServices { public IScheduler Scheduler; public ITcpConnector Tcp; public IUdpFactory Udp; public IFileStore Files; public ILog Log; public IRandomSource Random; }` (public fields).
  - `public sealed class SerialScheduler : IScheduler, IDisposable { public SerialScheduler(ILog log); }`: one dedicated thread draining a queue. `After` uses `System.Threading.Timer` to post.
  - `public sealed class SecureRandomSource : IRandomSource` on `RandomNumberGenerator`.
- Produces (test project, namespace `AppleTvIp.Core.Tests.Fakes`):
  - `ManualScheduler : IScheduler`: virtual time with `TimeSpan Now`, `void RunPending()`, `void Advance(TimeSpan by)` (runs due timers in time order, then pending posts), `bool RunUntil(Func<bool> cond, TimeSpan limit)`. `RunInBackground` runs `work` inline and posts the result.
  - `FakeTcpConnector : ITcpConnector`: `List<FakeTcpConnection> Connections`. Each `FakeTcpConnection` has `Host`, `Port`, `List<byte[]> Written`, `bool Closed`, and `Connected()`, `Deliver(byte[])`, `Drop(string reason)`, which call the handler through the scheduler.
  - `FakeUdpFactory : IUdpFactory`: `List<(string Host, int Port, byte[] Data)> Sent`, `void Deliver(string fromIp, byte[] data)`.
  - `MemoryFileStore : IFileStore`: `Dictionary<string,string> Files`, `bool FailReads`, `bool FailWrites`.
  - `ListLog : ILog`: `List<string> Lines`, `bool Has(string substring)`.
  - `QueueRandom : IRandomSource`: returns queued byte arrays in order and throws if the requested length doesn't match.

- [ ] **Step 1: Write the failing tests.**
  - `SerialSchedulerTests`:
    - `Posted_actions_run_in_order_on_one_thread`: 1,000 posts record `(index, ManagedThreadId)`. Indices are in order and every thread id is the same.
    - `After_runs_once_after_the_delay`: ≥ 100 ms after 100 ms, run once.
    - `Cancel_stops_a_pending_After`
    - `Background_result_is_posted_back_to_the_scheduler_thread`
    - `A_throwing_action_is_logged_and_the_queue_continues` (ports `test_worker` "a failing task calls on_error and the queue continues").
  - `ManualSchedulerTests`:
    - `Advance_runs_due_timers_in_time_order`
    - `RunUntil_stops_when_the_condition_holds`
- [ ] **Step 2:** Run `dotnet test --filter "FullyQualifiedName~Scheduler"`. Expected: build failure.
- [ ] **Step 3:** Implement the interfaces, `SerialScheduler`, `SecureRandomSource` and the test fakes.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass on `net8.0` and `net472`.
- [ ] **Step 5:** Create branch `phase-2-companion` from `main`. Commit (`feat(platform): scheduler, network and storage seams`), push.

### Task 2: mDNS

**Files:**
- Create: `src/AppleTvIp.Core/Net/Mdns.cs`
- Test: `tests/AppleTvIp.Core.Tests/Net/MdnsTests.cs`

**Interfaces:**
- Produces:
  - `public static class Mdns`:
    - `const string Service = "_companion-link._tcp.local"`
    - `static class Type { const ushort A = 1, Ptr = 12, Txt = 16, Srv = 33; }`
    - `static byte[] Query(ushort id, IEnumerable<string> names, ushort qtype = Type.Ptr)`
    - `static MdnsMessage Parse(byte[] data)`
    - `static List<CompanionService> Services(MdnsMessage msg)`
  - `public sealed class MdnsMessage { public ushort Id; public List<MdnsRecord> Records; }`
  - `public sealed class MdnsRecord { public string Name; public ushort Type; public uint Ttl; public object Data; }`. The `Data` value depends on the record type:
    - PTR: `string`
    - SRV: `SrvData { ushort Priority, Weight, Port; string Target; }`
    - A: `string` ("a.b.c.d")
    - TXT: `Dictionary<string,string>`
    - other types: `byte[]`
  - `public sealed class CompanionService { public string Name, FullName, Host, Ip; public int? Port; public Dictionary<string,string> Txt; }`. As in `src/net/mdns.lua`, there is one entry per PTR answer for `Service`, and fields missing from the message are null.

- [ ] **Step 1: Write the failing tests.** Port `tests/test_mdns.lua` case by case, using `mdns.json`:
  - `query` is byte-identical to dnslib;
  - every `response` vector gives its `services`;
  - the record fields;
  - every reject case;
  - another qtype.

  Add `Every_truncation_throws_FormatException`, which runs over every prefix of each response vector. Add `Compression_pointer_loop_throws`: a name whose compression pointer points to itself must throw `FormatException`, not hang.
- [ ] **Step 2:** Run `dotnet test --filter MdnsTests`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/net/mdns.lua`. Limit name-pointer jumps (at most 32) so a pointer loop ends in `FormatException`.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(net): mDNS query and parse`), push.

### Task 3: Credentials

**Files:**
- Create: `src/AppleTvIp.Core/Companion/Credentials.cs`
- Test: `tests/AppleTvIp.Core.Tests/Companion/CredentialsTests.cs`

**Interfaces:**
- Produces: `public sealed class Credentials { public byte[] Ltpk, Ltsk, AtvId, ClientId; public static Credentials Parse(string text); public string Format(); }`. The format is pyatv's `hex(ltpk):hex(ltsk):hex(atv_id):hex(client_id)`, lowercase on output. Surrounding whitespace is ignored. `Parse` throws `FormatException` with the Lua message, for example `credentials need 4 fields separated by ':'`.

- [ ] **Step 1: Write the failing tests.** Port the credential cases of `tests/test_credentials.lua`: round-trip, whitespace and each reject case. The `random.*` cases don't apply, because `SecureRandomSource` replaces `random.lua`.
- [ ] **Step 2:** Run `dotnet test --filter CredentialsTests`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/companion/credentials.lua`.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(companion): pyatv credential strings`), push.

### Task 4: Faster SRP on the RMC4

The RMC4 took 4.6 s per SRP step on `System.Numerics.BigInteger`.

**Files:**
- Modify: `src/AppleTvIp.Core/Crypto/SrpClient.cs`
- Modify: `spike/AppleTvIp.Spike/ControlSystem.cs` (add check `4c`)
- Test: `tests/AppleTvIp.Core.Tests/Crypto/SrpClientTests.cs`

**Interfaces:**
- Consumes/Produces: `SrpClient`'s public API is unchanged, and the public constructor uses BouncyCastle.
- Adds `internal enum ModPowKind { System, BouncyCastle }` and an `internal SrpClient(string username, string password, byte[] a32, ModPowKind kind)` constructor. This is a per-instance choice, not a static switch, because the tests run in parallel. Core gains `InternalsVisibleTo("AppleTvIp.Spike")` so the spike can time both kinds.

- [ ] **Step 1: Write the failing test.** `Bouncy_and_system_modpow_agree`: all six `srp.json` transcripts give the expected M1, K and M2 under both kinds. It fails to build until the internal constructor exists.
- [ ] **Step 2:** Run `dotnet test --filter SrpClientTests`. Expected: build failure.
- [ ] **Step 3:** Implement the BouncyCastle path with `Org.BouncyCastle.Math.BigInteger` and `ModPow` (created from unsigned big-endian bytes with `new BigInteger(1, bytes)`), and make it the default. Keep `System.Numerics` as the alternative. In the spike, check `4c` times one transcript under each kind and prints both.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass. Record the PC times for both kinds in the commit message.
- [ ] **Step 5:** Commit (`perf(crypto): SRP ModPow on BouncyCastle`), push. The RMC4 comparison runs in Task 11.

### Task 5: Pair-setup and pair-verify

**Files:**
- Create: `src/AppleTvIp.Core/Companion/PairSetup.cs`, `src/AppleTvIp.Core/Companion/PairVerify.cs`, `src/AppleTvIp.Core/Companion/PairingException.cs`
- Test: `tests/AppleTvIp.Core.Tests/Companion/PairingTests.cs`, `tests/AppleTvIp.Core.Tests/Companion/FakeAppleTvSide.cs` (the Apple TV's half of the exchange, ported from the helpers at the top of `tests/test_pairing.lua`)

**Interfaces:**
- Consumes:
  - `Tlv8`, `Opack`, `Frame`, `Aead`, `Hkdf`, `X25519`, `Ed25519` and `SrpClient` from Phase 1;
  - `Credentials` (Task 3);
  - `IRandomSource` (Task 1).
- Produces:
  - `public sealed class PairingException : Exception`. Its `Message` is the Lua error text: `Wrong PIN`, `Pair required`, `Apple TV signature invalid`, and so on.
  - `public sealed class PairSetup`. All methods throw `PairingException` on a protocol error.
    - `public const string DisplayName = "Apple TV to Crestron IP Plugin";`
    - `public PairSetup(IRandomSource random)`
    - `byte[] M1()`: the PS_Start frame
    - `void OnM2(OpackDict msg)`
    - `byte[] M3(string pin)`: SRP, the slow step
    - `void OnM4(OpackDict msg)`
    - `byte[] M5()`
    - `Credentials OnM6(OpackDict msg)`
  - `public sealed class PairVerify`:
    - `public PairVerify(Credentials creds, IRandomSource random)`
    - `byte[] M1()`: the PV_Start frame
    - `byte[] OnM2(OpackDict msg)`: returns the M3 frame
    - `void OnM4(OpackDict msg)`
    - `byte[] OutKey`, `byte[] InKey`: valid after `OnM4`

  Behaviour and messages are as in `src/companion/pairing.lua` without the `airplay` option, which belongs to Phase 4.

- [ ] **Step 1: Write the failing tests.** Port the Companion cases of `tests/test_pairing.lua`:
  - pair-verify:
    - M1, M2 and M3 accepted by the Apple TV side, with matching keys;
    - a bad signature;
    - a different Apple TV;
    - error TLVs giving `Pair required`;
  - pair-setup:
    - M1 contents (`method 0`, `state 1`, `_pwTy 1`);
    - M2 errors;
    - M3 carries srptools' A and M1 (from `srp.json` vector 1, with `QueueRandom`);
    - M4 right and wrong proof (wrong gives `Wrong PIN`);
    - M5 and M6 produce credentials the Apple TV side agrees with;
    - M6 with a bad signature is rejected.

  Skip the AirPlay and execution-cap cases. Add `M5_names_the_plugin_Apple_TV_to_Crestron_IP_Plugin`: decode M5's encrypted TLV 0x11 and assert OPACK `name == "Apple TV to Crestron IP Plugin"`.
- [ ] **Step 2:** Run `dotnet test --filter PairingTests`. Expected: build failure.
- [ ] **Step 3:** Implement as `src/companion/pairing.lua`.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(companion): pair-setup and pair-verify`), push.

### Task 6: Encrypted session

**Files:**
- Create: `src/AppleTvIp.Core/Companion/Session.cs`
- Test: `tests/AppleTvIp.Core.Tests/Companion/SessionTests.cs`

**Interfaces:**
- Produces: `public sealed class Session`:
  - `public Session(byte[] outKey, byte[] inKey, Action<byte[]> write)`
  - `void Request(string name, OpackDict content, Action<OpackDict, string> onReply)`: the reply, or `(null, error)` where the error is the response's `_em`
  - `void Event(string name, OpackDict content)`
  - `void Hid(int code, bool pressed)`
  - `void OnEvent(string name, Action<object, OpackDict> handler)`
  - `Action<OpackDict> OnMessage`
  - `bool Receive(byte frameType, byte[] header, byte[] payload)`: false sets `Error`
  - `string Error`
  - `int Pending`

  Message shape `{_i, _t, _c, _x}`, transaction ids and counters are as in `src/companion/session.lua`. The class is not thread-safe; the controller calls it on the scheduler only.

- [ ] **Step 1: Write the failing tests.** Port `tests/test_session.lua`:
  - the captured keys and frames copied as literals; each outgoing case seals to the captured frame, and each incoming case decrypts and passes its checks;
  - wrong counter rejected;
  - request gets its reply once, and `_em` becomes an error;
  - events reach handlers;
  - `Hid` builds pyatv's `_hidC` request.

  Skip the cap case.
- [ ] **Step 2:** Run `dotnet test --filter SessionTests`. Expected: build failure.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(companion): encrypted session`), push.

### Task 7: Keyboard and app slots

**Files:**
- Create: `src/AppleTvIp.Core/Companion/Keyboard.cs`, `src/AppleTvIp.Core/Controller/AppSlots.cs`
- Test: `tests/AppleTvIp.Core.Tests/Companion/KeyboardTests.cs`, `tests/AppleTvIp.Core.Tests/Controller/AppSlotsTests.cs`

**Interfaces:**
- Consumes: `Session` (Task 6), `Bplist` (Phase 1).
- Produces:
  - `public enum KeyboardOp { Append, Set, Clear, Backspace }`
  - `public static class Keyboard`:
    - `byte[] ClearPayload(byte[] sessionUuid)`
    - `byte[] InsertPayload(byte[] sessionUuid, string text)`
    - `bool ReadState(byte[] tiD, out byte[] sessionUuid, out string text)`
    - `string DropLastChar(string text)`: removes one whole character, keeping surrogate pairs together
    - `byte[] TiDOf(object content)`
    - `void Run(Session session, KeyboardOp op, string arg, Action<string, string> done)`: `done(newText, null)` or `done(null, error)`; the error is `no text field` when none is active

    All as `src/companion/keyboard.lua`.
  - `public sealed class AppSlots`. It ports `src/plugin/apps.lua`, with the Q-SYS dropdown replaced by text assignment:
    - `public AppSlots(int count)`
    - `void SetList(IList<KeyValuePair<string,string>> bundleIdToName)`: in the Apple TV's order
    - `bool Prefill()`
    - `List<AppEntry> Installed()`: in pre-fill order, the `PRIORITY` list first, then the Apple TV's order
    - `bool Assign(int slot, string text)`: `-` blanks the slot; otherwise it matches an exact bundle id, else the label `Name (bundle id)`, else a case-insensitive name (first match in `Installed()` order). Unknown text is ignored (returns false).
    - `AppSlot Slot(int i)`: 1-based; `Id` is null (never chosen), `-` or a bundle id; also `Name`, `Installed`
    - `string Save()`, `void Load(string text)`: format `NN=<bundle id or ->` with `\t<name>`, as the Lua
  - `public sealed class AppEntry { public string BundleId, Name, Label; }`. `Label` is the name, or `Name (bundle id)` when two apps share a name.
  - `public sealed class AppSlot { public string Id, Name; public bool Installed; }`
  - `AppSlots.Priority` is copied from `M.PRIORITY` in `apps.lua`.

- [ ] **Step 1: Write the failing tests.**
  - `KeyboardTests`, ported from `tests/test_keyboard.lua`:
    - append;
    - set, clear and backspace;
    - no text field.
  - `KeyboardTests`, ported from the keyboard cases of `tests/test_bplist.lua`:
    - clear and insert payloads byte-identical to the `bplist.json` vectors;
    - the archive vector gives the session and the text `Plex seaérch`;
    - backspace on `café` gives `caf` and on `tea ☕` gives `tea `.
  - Add `Backspace_keeps_surrogate_pairs_whole`: `"a🎵"` gives `"a"`.
  - `AppSlotsTests`: port `tests/test_apps.lua`. Replace the dropdown cases with `Installed_lists_priority_apps_first_then_the_Apple_TVs_order`, `Assign_accepts_bundle_id_label_or_name` and `Assign_ignores_unknown_text`.
- [ ] **Step 2:** Run `dotnet test --filter "KeyboardTests|AppSlotsTests"`. Expected: build failure.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(companion): keyboard and app slots`), push.

### Task 8: Controller: discovery, pairing, connection and status

**Files:**
- Create: `src/AppleTvIp.Core/Controller/AppleTvController.cs`, `src/AppleTvIp.Core/Controller/IControllerView.cs`, `src/AppleTvIp.Core/Controller/ControllerOptions.cs`, `src/AppleTvIp.Core/Controller/Enums.cs`
- Test: `tests/AppleTvIp.Core.Tests/Controller/ControllerConnectionTests.cs`, `tests/AppleTvIp.Core.Tests/Fakes/RecordingView.cs`

**Interfaces:**
- Consumes: everything above.
- Produces:
  - `public enum StatusCode { Ok = 0, Compromised = 1, Fault = 2, NotPresent = 3, Missing = 4, Initializing = 5 }`
  - `[Flags] public enum MediaFlags { None = 0, Play = 0x1, Pause = 0x2, Next = 0x4, Previous = 0x8, FastForward = 0x10, Rewind = 0x20, Volume = 0x100, SkipForward = 0x200, SkipBackward = 0x400 }`
  - `public enum RemoteKey { Up = 1, Down = 2, Left = 3, Right = 4, Menu = 5, Select = 6, Home = 7, VolumeUp = 8, VolumeDown = 9, PlayPause = 14 }`
  - `public sealed class ControllerOptions { public string IpAddress = ""; public string DeviceName = ""; public int AppSlots = 50; public int MdnsPort = 5353; }`
  - `public interface IControllerView`, called on the scheduler thread:
    - `void Status(StatusCode code, string text)`
    - `void Connected(bool on)`
    - `void DeviceName(string name)`
    - `void Credentials(string text)`
    - `void PinNeeded(bool on)`
    - `void Availability(MediaFlags flags)`
    - `void Keyboard(bool active, string text)`: a null text means unchanged
    - `void AppSlot(int slot, string name)`: 1-based; an empty string means empty
    - `void InstalledApps(IReadOnlyList<string> names)`: labels in pre-fill order, capped at `AppSlots`
  - `public sealed class AppleTvController`:
    - `public AppleTvController(ControllerOptions options, PlatformServices platform, IControllerView view)`
    - `void Start()`, `void Stop()`, `void Pair()`, `void SubmitPin(string pin)`, `void Unpair()`, `void SetCredentials(string text)`

    Every public method posts onto the scheduler and returns at once. Task 9 adds the rest.
  - `RecordingView` (test) stores the last value of each output and a `List<string> StatusHistory`.

The behaviour ports `src/plugin/controller.lua`'s credentials, connection, discovery, frames, session start, pair-verify, pair-setup, connect and retry sections, with the timings and texts from Global Constraints. In the session start, `_systemInfo` `name` is `PairSetup.DisplayName`. The generation counter discards stale timer and socket callbacks.

- [ ] **Step 1: Write the failing tests.** Use `ManualScheduler`, the fakes and `RecordingView`, and port these cases from `tests/test_controller.lua`:
  - no credentials gives `Not paired` and sends nothing;
  - malformed credentials give `Credentials invalid`;
  - discovery by name over multicast sends the query to `224.0.0.251`, then connects to the SRV port, then sends PV_Start with `_auTy 4`;
  - an IP address sends the query straight to that IP;
  - `Apple TV not found` after 4 tries, then a retry 15 s later;
  - a dropped connection retries after 2 s with a fresh discovery;
  - Pair connects and sends PS_Start, and Unpair clears the credentials and the file;
  - with an IP set, the reported name replaces Device name;
  - credentials stay keyed by IP;
  - Pair pressed before the 0.5 s startup connect is not cut off.

  Then a full pair-and-connect test, `Pair_then_PIN_then_verify_then_session_start_reaches_Connected`, driving `FakeAppleTvSide` (Task 5) through the fake TCP connection and answering the startup requests `_systemInfo`, `_touchStart`, `_sessionStart`, `TVRCSessionStart` and `_tiStart`. Check `Connected`, the saved `<ip>.txt`, and `_systemInfo.name == "Apple TV to Crestron IP Plugin"`.

  Add the five Review Focus tests:
  - `Key_presses_from_eight_threads_keep_frames_in_counter_order`. This one uses `SerialScheduler` and a loopback fake: eight threads × 50 `Key` calls, after which the Apple TV side decrypts every frame in order. It lands after Task 9 adds `Key`, so write it here as a pending skip and enable it in Task 9.
  - `Refused_connection_retries_with_backoff_2_4_8_30`
  - `Reconnect_uses_the_port_from_fresh_discovery`
  - `Failing_file_store_is_logged_and_pairing_still_connects`
  - `Pin_entered_before_M2_is_used_when_M2_arrives`, which also checks that the PIN `" 1234 "` is accepted.
- [ ] **Step 2:** Run `dotnet test --filter ControllerConnectionTests`. Expected: build failure.
- [ ] **Step 3:** Implement. The `OnM2`/`M3` pairing work runs through `IScheduler.RunInBackground`. Socket data goes through a `FrameReader`.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass, with the threads test skipped until Task 9.
- [ ] **Step 5:** Commit (`feat(controller): discovery, pairing and connection`), push.

### Task 9: Controller: remote, media, keyboard and apps

**Files:**
- Modify: `src/AppleTvIp.Core/Controller/AppleTvController.cs`
- Test: `tests/AppleTvIp.Core.Tests/Controller/ControllerCommandTests.cs`; enable the threads test in `ControllerConnectionTests.cs`

**Interfaces:**
- Produces, on `AppleTvController`. Each method posts onto the scheduler; while not connected it logs `<name> ignored: not connected` and sends nothing.
  - `void Key(RemoteKey key, bool pressed)`: `_hidC` press or release
  - `void Previous()`, `void Next()`: `_mcc` 4 and 3
  - `void SkipBack()`, `void SkipForward()`: `_mcc` 7 with `_skpS` −10.0 or +10.0
  - `void FastForward(bool pressed)`: `_mcc` 8 on press, 9 on release
  - `void Rewind(bool pressed)`: `_mcc` 10 on press, 11 on release
  - `void KeyboardSet(string text)`, `void KeyboardAppend(string text)`, `void KeyboardBackspace()`, `void KeyboardClear()`: queued and merged as in the Lua `kb_next`
  - `void LaunchApp(int slot)`: `_launchApp` `_bundleID`; logs and skips a slot with no installed app
  - `void AssignAppSlot(int slot, string text)`: saves `<key>-apps.txt` when it changes something, then refreshes `AppSlot` and `InstalledApps`
  - `void RefreshApps()`: `FetchLaunchableApplicationsEvent`
  - On connect it fetches apps, pre-fills, saves and shows the slots.
  - The `_iMC` event updates `Availability`. `_tiStarted` and `_tiStopped` update `Keyboard`. On disconnect, availability is cleared and the keyboard goes inactive.

- [ ] **Step 1: Write the failing tests** against a connected controller. Build the helper `ConnectedController()` from Task 8's full pair-and-connect setup.
  - Port the remaining `test_controller.lua` cases: app buttons, track and volume keys ignored while not connected.
  - Mirror E2E scenario 1's checks from `tests/e2e/run.lua`:
    - Up press/release and Select press/release reach the Apple TV as `_hidC` 1 and 6;
    - Next sends `_mcc` 3;
    - Volume Up sends HID 8 press and release;
    - slots pre-fill TV, YouTube and Plex from a three-app list;
    - App 1 opens `com.apple.TVWatchList`;
    - `AssignAppSlot(3, "Settings")` sets slot 3;
    - `_iMC` flags 1807 light Play, Pause, Next, Previous, FastForward, Rewind and Volume, and leave SkipForward and SkipBackward off;
    - skip forward sends `_skpS 10.0`;
    - fast forward sends 8, then 9;
    - with no text field, a key does nothing;
    - with a field: Append `A` then `b` gives `Ab`, Backspace gives `A`, and `Set("café")` gives `café`.
  - Enable `Key_presses_from_eight_threads_keep_frames_in_counter_order`.
- [ ] **Step 2:** Run `dotnet test --filter ControllerCommandTests`. Expected: build failure.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test`. Expected: all pass, including the threads test.
- [ ] **Step 5:** Commit (`feat(controller): remote, media, keyboard and apps`), push.

### Task 10: Real sockets, file store and the end-to-end test

**Files:**
- Create: `src/AppleTvIp.Core/Platform/SocketTcpConnector.cs`, `src/AppleTvIp.Core/Platform/SocketUdpFactory.cs`, `src/AppleTvIp.Core/Platform/DirectoryFileStore.cs`
- Create: `tests/e2e/fake_atv.py` (copied unchanged from the Q-SYS repo), `tools/setup_e2e.ps1`
- Modify: `.gitignore` (add `.venv-e2e/`)
- Test: `tests/AppleTvIp.Core.Tests/Platform/SocketTests.cs`, `tests/AppleTvIp.Core.Tests/E2E/CompanionE2ETests.cs`

**Interfaces:**
- Consumes: `IScheduler` (handlers posted onto it), `AppleTvController`.
- Produces:
  - `public sealed class SocketTcpConnector : ITcpConnector { public SocketTcpConnector(IScheduler scheduler); }`, on `System.Net.Sockets.TcpClient`. It uses a 5 s connect timeout and a background receive loop, and posts `OnConnected`, `OnData` and `OnClosed` to the scheduler.
  - `public sealed class SocketUdpFactory : IUdpFactory { public SocketUdpFactory(IScheduler scheduler); }`, on `UdpClient` bound to an ephemeral port.
  - `public sealed class DirectoryFileStore : IFileStore { public DirectoryFileStore(string directory); }`, which creates the directory on the first write.
  - `tools/setup_e2e.ps1` creates `.venv-e2e` with `python -m venv` and `pip install cryptography "srptools<2" pyatv==0.18.0 dnslib`.
  - The E2E tests are `[Trait("Category","E2E")]`. They read the venv's Python from `ATV_E2E_PYTHON` (default `.venv-e2e\Scripts\python.exe`) and are skipped with a message when it is missing. They start `fake_atv.py --port 49999 --mdns-port 49998 --airplay-port 49997` in a temp directory and wait for `READY`. Each test drives the controller with `SerialScheduler`, the real sockets and a `DirectoryFileStore` in the temp directory. Options: `IpAddress = "127.0.0.1"`, `MdnsPort = 49998`.

- [ ] **Step 1: Write the failing tests.**
  - `SocketTests`:
    - `Tcp_connects_sends_receives_and_reports_close`, against a loopback `TcpListener`;
    - `Tcp_refused_reports_OnClosed_not_an_exception`;
    - `Udp_send_and_receive_on_loopback`;
    - `DirectoryFileStore_reads_null_for_missing_and_round_trips_text`.
  - `CompanionE2ETests`, porting scenarios 1–5 of `tests/e2e/run.lua`:
    1. Not paired, then Pair. Asks for the PIN, `SubmitPin("1111")`, pairs and connects. Credentials are saved. The remote, media, apps and keyboard checks pass against the fake's event lines: `HID 1 1`, `LAUNCH com.apple.TVWatchList`, `MCC 3`, `MCC 7 10.0`, `TEXT Ab`, `TEXT café`.
    2. A new controller with the same directory connects from the file.
    3. Wrong PIN reports `Wrong PIN` and keeps the old credentials.
    4. `drop-next` gives `Connection lost…`, then a reconnect.
    5. Credentials from another Apple TV give `Pair required`.
- [ ] **Step 2:** Run `dotnet test --filter SocketTests`. Expected: build failure. Run `pwsh tools/setup_e2e.ps1`, then `dotnet test --filter Category=E2E`. Expected: build failure.
- [ ] **Step 3:** Implement the three classes. If `fake_atv.py` fails on Windows, run it in WSL with its ports forwarded to localhost, and record that as a ruling.
- [ ] **Step 4:** Run `dotnet test`, then `dotnet test --filter Category=E2E`. Expected: all pass, with E2E 5 of 5 scenarios.
- [ ] **Step 5:** Commit (`test(e2e): controller against the fake Apple TV`), push.

### Task 11: Hardware checks (needs the owner)

**Files:**
- Create: `tools/AppleTvIp.Cli/AppleTvIp.Cli.csproj` (`net8.0`, references Core), `tools/AppleTvIp.Cli/Program.cs`
- Modify: `spike/README.md` (append results)

**Interfaces:**
- Consumes: `AppleTvController` with `SerialScheduler`, the real sockets and `DirectoryFileStore` (`%LOCALAPPDATA%\AppleTvIp`).
- Produces: a console tool, `dotnet run --project tools/AppleTvIp.Cli -- --ip 10.0.5.118` (or `--name "<Apple TV name>"`). It reads lines from stdin:
  - `pair`, `pin <n>`, `unpair`
  - `key <up|down|left|right|select|menu|home|playpause|volup|voldown>` (press and release)
  - `next`, `prev`, `skip+`, `skip-`
  - `type <text>`, `back`, `clear`
  - `apps`, `launch <n>`
  - `quit`

  It prints every `IControllerView` call with a timestamp.

- [ ] **Step 1:** Build the tool, then run it in a Terminal tab against the **Living room Apple TV** (10.0.5.118, AppleTV14,1, Companion port 49437, found by discovery). Expected: it discovers and shows `Not paired`.
- [ ] **Step 2:** `pair`. The owner reads the PIN off the TV and types `pin <n>`. Expected: `Connected` within about 1 s on the PC. The Apple TV lists **Apple TV to Crestron IP Plugin** under Settings > Remotes and Devices; the owner confirms.
- [ ] **Step 3:** Run `key up`, `key select`, `apps`, `launch 1`, then `type test` in a search field. Expected: the owner sees each on the TV. `apps` lists the installed apps, priority apps first.
- [ ] **Step 4:** Quit and start again. Expected: it connects from the saved file without pairing. Then quit and start with `--name "Living room Apple TV"` and no `--ip`. Expected: discovery by name over multicast finds it and connects. Discovery by name was never tried on hardware with Q-SYS. With no IP set, the credentials are keyed by the name, so expect `Not paired`, pair again, and record that this is by design.
- [ ] **Step 5:** Rebuild the spike with check `4c`. Run the Phase 0 runner script (the owner types the RMC4 password) and record the SRP time under both ModPow kinds in `spike/README.md`. Expected: BouncyCastle is faster than the 4.6 s from Phase 0; record whatever it is.
- [ ] **Step 6:** Commit (`test: Companion on the Living room Apple TV; SRP on the RMC4`), push.
