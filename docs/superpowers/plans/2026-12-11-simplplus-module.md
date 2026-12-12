# SIMPL+ Module — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship the module integrators drop into SIMPL Windows. It consists of a SIMPL# library (`AppleTV-IP.clz`, carrying Core and BouncyCastle) and a SIMPL+ wrapper (`AppleTV-IP.usp`) exposing the design's join list. It must be proven on the owner's RMC4 against the Living room Apple TV, and released as 1.0.0.

**Architecture:**
- **Core:** a new platform-neutral `ModuleBridge` turns `IControllerView` calls into numbered digital, analog and string outputs. It applies the SIMPL-facing rules: ASCII-safe text, analog clamping, the app-slot start-up window and repeated-credential suppression. It forwards numbered inputs to `AppleTvController`, so all of this is unit-tested on the PC.
- **`AppleTvIp.Crestron`** (net472, Crestron SIMPL# Library SDK):
  - `AppleTvModule`, the class SIMPL+ creates, with `ushort`/`string` methods and three output delegates;
  - the 4-Series log and file-store adapters;
  - program-stop handling.
- **SIMPL+ file:** declares the signals and parameters and does nothing but forward.
- **Build:** `dotnet build` produces the `.clz`, and `SPlusCC.exe \rebuild … \target series4` compiles the `.usp` with no SIMPL Windows window. Both were confirmed on this PC (Dec 11, 2026), and the `.clz` carries `BouncyCastle.Cryptography.dll` automatically.

**Tech Stack:**
- C# 12; Core on `netstandard2.0`; the Crestron library on `net472`.
- `Crestron.SimplSharp.SDK.Library` 2.22.59.
- SIMPL+ for 4-Series.
- xUnit on `net8.0` + `net472`.

**Spec:** `docs/superpowers/specs/2026-12-11-crestron-port-design.md`. Its "Module interface (join list)" is the contract, with the Now Playing rows as built. The carry-over items this plan picks up are in `docs/superpowers/notes/2026-12-11-phase2-carryover.md` (both sections).

## Global Constraints

- All Core rules hold:
  - `netstandard2.0`, no Crestron references in Core;
  - the controller's threading rules (post onto the scheduler, `ToView`, guards, generation);
  - tests on `net8.0` and `net472`.
- Only `src/AppleTvIp.Crestron` references the Crestron SDK; nothing in it holds logic that Core tests could cover instead.
- **SIMPL+ facts from the toolchain check:**
  - A C# delegate parameter of type `SimplSharpString` is declared `STRING` in the SIMPL+ callback (`callback function H(STRING value)`); `SIMPLSHARPSTRING` is rejected by the compiler.
  - `ushort` maps to `INTEGER`.
  - Delegates are attached with `RegisterDelegate(obj, Property, Handler)` after `WaitForInitializationComplete()`.
  - The library is named with `#USER_SIMPLSHARP_LIBRARY "AppleTV-IP"` and must sit beside the `.usp`.
- **Text to SIMPL:**
  - Strings pass through `ModuleBridge.ToSimpl`, which maps:
    - "…" to "..."
    - "’" and "‘" to "'"
    - "“" and "”" to `"`
    - "–" and "—" to "-"
  - Any other character above U+00FF becomes "?". Latin-1 characters (é, ü) pass unchanged, because SIMPL strings are 8-bit.
  - Name matching normalises "’" to "'" on both sides.
- **Analogs** are clamped to 0–65535.
- **Join list:** names, directions and meanings are exactly the spec's table. The numeric ids are this plan's (`Joins.cs`) and appear only between the C# and the `.usp`.
- **Module identity:**
  - symbol name `Apple TV IP`;
  - SIMPL category: the closest `#CATEGORY` from the SIMPL+ category list for a media device (builder's call; check the number against the SIMPL+ help, don't guess). "Smart Spaces WI" goes in the symbol help, since SIMPL+ can't name a custom folder;
  - pairing name `Apple TV to Crestron IP Plugin`;
  - version `1.0.0`, MIT.
- **Storage:** `<root>/user/AppleTV-IP/`. `<root>` comes from `Crestron.SimplSharp.CrestronIO.Directory.GetApplicationRootDirectory()`; when that is empty (as observed on the RMC4), the path is `/user/AppleTV-IP/`. Task 6 confirms it over SFTP.
- **Logging:**
  - with `Debug` on, every controller log line goes to the console (`CrestronConsole.PrintLine`, prefixed `AppleTV-IP[<ip or name>]:`);
  - the error log gets only module start (one `ErrorLog.Notice` with the version) and unexpected exceptions (`ErrorLog.Error`);
  - credentials are never logged.
- Commit after every task on branch `simplplus-module`, with messages ending in the Co-Authored-By line of the model that wrote the commit. Push the branch to `github` and `forgejo`, retrying Forgejo once.

## Review Focus

1. **SIMPL+ start-up bursts.** At program start, SIMPL raises every input's change event: static strings into `App_Slot$`, a pasted `Credentials$`, held keys at 0. None of these may undo saved state or drop a live session. Task 2 adds `Start_up_burst_keeps_saved_slots_and_does_not_reconnect`.
2. **Program stop and reload.** Stopping the program must end every thread and socket within a second, or the RMC4 hangs the reload. Task 3 adds `Stop_disposes_the_scheduler_and_closes_sockets` (Core, against `SerialScheduler` and the socket classes); Task 6 checks it on hardware with `progreset`.
3. **Non-ASCII and long text reaching a panel.** Titles such as "Beyoncé – Café ✓" must not arrive mangled, or as text over the panel's string limit. Task 2 adds `Text_is_made_ascii_safe_and_capped_at_255_chars`, capping string outputs at 255 characters with "...".
4. **Two module instances in one program.** Each must have its own controller, scheduler and files, and must never cross-talk. Task 3 adds `Two_modules_keep_separate_state`.
5. **The SIMPL+ thread calling while the scheduler is busy.** A held key pressed during a 4 s pairing must not block SIMPL+. Every `AppleTvModule` method returns at once (it posts), and Task 3 adds `Module_methods_return_while_the_scheduler_is_blocked`.

---

### Task 1: Controller changes the module needs

**Files:**
- Modify: `src/AppleTvIp.Core/Controller/AppleTvController.cs`, `.Commands.cs`, `IControllerView.cs`, `AppSlots.cs`
- Test: `tests/AppleTvIp.Core.Tests/Controller/ControllerCommandTests.cs`, `ControllerConnectionTests.cs`, `AppSlotsTests.cs`

**Interfaces:**
- Produces:
  - `IControllerView.AppCount(int installed)`: the uncapped number of installed apps, sent with `InstalledApps`. Carry-over M5.
  - `SetCredentials(text)` ignores text that parses and formats to the credentials already in use: no save and no reconnect (carry-over M6). `SetAirPlayCredentials` does the same.
  - `Availability` passes only the defined `MediaFlags` bits; undefined bits are masked off.
  - `AppSlots.Assign` before `SetList` accepts an exact bundle id (text containing a "." and no spaces) and saves it. Names and labels still need the list (carry-over M4).

- [ ] **Step 1: Write the failing tests:**
  - `App_count_reports_every_installed_app_beyond_the_slot_count`: 106 apps, 50 slots → `AppCount(106)`.
  - `Re_sent_identical_credentials_do_not_reconnect`: connected, then `SetCredentials(same text)` → still one TCP connection and no file write.
  - `Undefined_media_flag_bits_are_masked`: `_mcF` 463 → flags without 0x40/0x80.
  - `Assign_accepts_a_bundle_id_before_the_list_arrives`
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~Controller"`. Expected: the new tests FAIL.
- [ ] **Step 3:** Implement. Update `RecordingView`, the CLI `ConsoleView` and the harness for `AppCount`.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Create branch `simplplus-module` from `main`. Commit (`feat(controller): app count, repeated credentials, flag mask, early bundle ids`), push.

### Task 2: `ModuleBridge` — joins, text and start-up rules (Core)

**Files:**
- Create: `src/AppleTvIp.Core/Module/Joins.cs`, `src/AppleTvIp.Core/Module/ModuleBridge.cs`, `src/AppleTvIp.Core/Module/ModuleSettings.cs`
- Test: `tests/AppleTvIp.Core.Tests/Module/ModuleBridgeTests.cs`

**Interfaces:**
- Produces:
  - `public interface IJoinSink { void Digital(ushort id, bool value); void Analog(ushort id, ushort value); void Text(ushort id, string value); }`. It is called on the scheduler thread.
  - `public static class Joins`, with one `const ushort` per join and contiguous ranges for the arrays:
    - digital outputs 1–99: `Connected = 1`, `PinNeeded = 2`, `AvailPlay = 10` … `AvailSkipBack = 18` (spec order), `KeyboardActive = 20`, `NpConnected = 30`, `NpPlaying = 31`, `NpShuffleOn = 32`;
    - analog outputs 1–99: `StatusCode = 1`, `AppCount = 2`, `NpPosition = 10`, `NpDuration = 11`, `NpProgress = 12`, `NpRepeatState = 13`;
    - string outputs:
      - single strings 1–99: `Status = 1`, `CredentialsOut = 2`, `AirPlayCredentialsOut = 3`, `DeviceNameOut = 4`, `KeyboardText = 5`, `NpStatus = 10`, `NpApp = 11`, `NpTitle = 12`, `NpArtist = 13`, `NpAlbum = 14`, `NpGenre = 15`, `NpState = 16`, `NpPositionText = 17`, `NpDurationText = 18`;
      - `AppNameBase = 100` (+1..50);
      - `InstalledAppBase = 200` (+1..50).
    - Input ids follow the same scheme, as the `In*` constants:
      - digital: `Pair = 1`, `Unpair = 2`, keys `KeyUp = 10` … in the spec's order, `Previous = 30`, `Next = 31`, `SkipBack = 32`, `SkipForward = 33`, `KeyboardBackspace = 40`, `KeyboardClear = 41`, `RefreshApps = 50`, `NpPlayPause = 60` … `NpShuffle = 64`, `AppLaunchBase = 100` (+1..50);
      - analog: `NpSeek = 1`, `NpSeekProgress = 2`;
      - string: `Pin = 1`, `Credentials = 2`, `AirPlayCredentials = 3`, `KeyboardSet = 4`, `KeyboardAppend = 5`, `AppSlotBase = 100` (+1..50).
  - `public sealed class ModuleSettings { public string IpAddress = "", DeviceName = ""; public bool NowPlaying, Debug; }`
  - `public sealed class ModuleBridge : IControllerView`:
    - `public ModuleBridge(IJoinSink sink, IScheduler scheduler)`
    - `public AppleTvController Controller { set; }`
    - `public void DigitalIn(ushort id, bool value)`, `public void AnalogIn(ushort id, ushort value)`, `public void TextIn(ushort id, string value)`. These map ids to controller calls. Held keys send press on true and release on false; the other digitals act on the rising edge.
    - `public static string ToSimpl(string text)`: the Global Constraints mapping plus the 255-character cap.
  - **Rules:**
    - `App_Slot$` input is ignored until 5 s after `Start` (the start-up window).
    - A blank `TextIn` is ignored for `Pin`, `Credentials`, `AirPlayCredentials` and `AppSlot*`.
    - `KeyboardAppend` with "" is ignored.

- [ ] **Step 1: Write the failing tests** (with `ManualScheduler`, the harness's connected controller, and a recording `IJoinSink`):
  - `Status_and_connected_map_to_their_joins`
  - `Each_held_key_sends_press_then_release`: all 12, checked on the Apple TV side as `_hidC`/`_mcc` codes.
  - `App_launch_array_maps_to_slots_1_to_50`
  - `Now_playing_view_maps_to_np_joins`: every `NowPlayingView` field to its join, using the Task 7 Music track values.
  - `Text_is_made_ascii_safe_and_capped_at_255_chars`: `"Beyoncé – Café ✓…"` → `"Beyoncé - Café ?..."`, and a 300-character title → 252 characters plus "...".
  - `Analogs_are_clamped_to_65535`: a duration of 100000 s → 65535.
  - `Start_up_burst_keeps_saved_slots_and_does_not_reconnect`: saved slots and credentials exist; within the first 5 s, `TextIn(AppSlotBase+1, "Netflix")`, `TextIn(Credentials, <same saved string>)` and digital zeros on every key → the slot file is unchanged, there is one TCP connection, and no key is sent.
  - `App_slot_after_the_window_is_applied_and_saved`
  - `Name_matching_ignores_curly_apostrophes`: `DeviceName "Yara’s Apple TV"` matches a typed "Yara's Apple TV". Use the `Device_Name` parameter path through `ControllerOptions`.
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~ModuleBridge"`. Expected: build failure.
- [ ] **Step 3:** Implement. Name normalisation lives in the controller's name match (`AppleTvController.Network.cs`), not only in the bridge.
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 5:** Commit (`feat(module): join map, SIMPL text rules and start-up window`), push.

### Task 3: The Crestron library (`AppleTV-IP.clz`)

**Files:**
- Create: `src/AppleTvIp.Crestron/AppleTvIp.Crestron.csproj` (`net472`; `Crestron.SimplSharp.SDK.Library` 2.22.59; references Core; `AssemblyName` `AppleTV-IP`)
- Create: `src/AppleTvIp.Crestron/AppleTvModule.cs`, `CrestronLog.cs`, `StoragePath.cs`
- Create: `src/AppleTvIp.Core/Module/ModuleHost.cs` (Core: builds the platform from injectable factories, owns `SerialScheduler`, start and stop)
- Modify: `AppleTvIp.sln`
- Test: `tests/AppleTvIp.Core.Tests/Module/ModuleHostTests.cs`

**Interfaces:**
- Produces:
  - Core: `public sealed class ModuleHost : IDisposable`:
    - `public ModuleHost(ModuleSettings settings, IJoinSink sink, ILog log, IFileStore files, Func<IScheduler, ITcpConnector> tcp = null, Func<IScheduler, IUdpFactory> udp = null)`. The defaults are `SocketTcpConnector`/`SocketUdpFactory`.
    - `public ModuleBridge Bridge { get; }`
    - `public void Start()`
    - `public void Dispose()`: stops the controller, waits up to 1 s for it, disposes the scheduler and closes sockets.
  - Crestron: `public class AppleTvModule`:
    - parameterless constructor for SIMPL+;
    - `public void Initialize(string ipAddress, string deviceName, ushort nowPlaying, ushort debug)`
    - `public void Digital(ushort id, ushort value)`, `public void Analog(ushort id, ushort value)`, `public void Text(ushort id, string value)`
    - `public DigitalOutput OnDigital { get; set; }`, `public AnalogOutput OnAnalog { get; set; }`, `public TextOutput OnText { get; set; }`
    - delegates `public delegate void DigitalOutput(ushort id, ushort value)`, `AnalogOutput(ushort id, ushort value)`, `TextOutput(ushort id, SimplSharpString value)`
    - subscribes to `CrestronEnvironment.ProgramStatusEventHandler` and disposes the host on `eProgramStatusEventType.Stopping`;
    - every public method is wrapped in try/catch with `ErrorLog.Error`, so nothing throws into SIMPL+.
  - `StoragePath.Resolve(string root) -> string`: `<root>/user/AppleTV-IP/`, or `/user/AppleTV-IP/` when root is empty. Tested through a Core copy, or by making it pure and linked into the test project.

- [ ] **Step 1: Write the failing Core tests:**
  - `Stop_disposes_the_scheduler_and_closes_sockets`: a real `SerialScheduler` and a loopback listener; after `Dispose()`, the socket is closed and the scheduler thread has exited within 1 s.
  - `Two_modules_keep_separate_state`: two hosts with different IPs and file stores; pairing one doesn't touch the other's files or outputs.
  - `Module_methods_return_while_the_scheduler_is_blocked`: post a 3 s blocking action, then `Bridge.DigitalIn` returns in under 50 ms.
  - `Storage_path_falls_back_to_slash_user`
- [ ] **Step 2:** Run `dotnet test AppleTvIp.sln --filter "FullyQualifiedName~ModuleHost"`. Expected: build failure.
- [ ] **Step 3:** Implement `ModuleHost`, then the Crestron project. Build it with `dotnet build -c Release src/AppleTvIp.Crestron`. Expected: `AppleTV-IP.clz` that contains `AppleTV-IP.dll`, `AppleTvIp.Core.dll` and `BouncyCastle.Cryptography.dll` (list it with `python -c "import zipfile…"`).
- [ ] **Step 4:** Run `dotnet test AppleTvIp.sln`. Expected: all pass. The Crestron project builds with 0 warnings.
- [ ] **Step 5:** Commit (`feat(crestron): SIMPL# library and module host`), push.

### Task 4: The SIMPL+ module and the build script

**Files:**
- Create: `simplplus/AppleTV-IP.usp` (CRLF line endings; add `*.usp text eol=crlf` to `.gitattributes`)
- Create: `tools/build_module.ps1`
- Create: `dist/` outputs, committed: `AppleTV-IP.clz` and `AppleTV-IP.usp`

**Interfaces:**
- Consumes: `AppleTvModule` and the `Joins` ids.
- The `.usp` declares exactly the spec's join list, with these SIMPL+ types:
  - `DIGITAL_INPUT` for digitals, with the held keys using `PUSH` and `RELEASE`;
  - `ANALOG_INPUT` for `NP_Seek` and `NP_Seek_Progress`;
  - `STRING_INPUT` for strings, sized `PIN$[8]`, `Credentials$[600]`, `AirPlay_Credentials$[600]`, `Keyboard_Set$[255]`, `Keyboard_Append$[64]`, `App_Slot$[50][128]`;
  - arrays `App_Launch[50]`, `App_Slot$[50]`, `App_Name$[50]`, `Installed_App$[50]`;
  - the outputs as `DIGITAL_OUTPUT`, `ANALOG_OUTPUT` and `STRING_OUTPUT`;
  - `STRING_PARAMETER IP_Address[64]`, `Device_Name[64]`; `INTEGER_PARAMETER Now_Playing`, `Debug` (with `#BEGIN_PARAMETER_PROPERTIES` valid values 0/1, default 0).
- The three callbacks (`callback function OnD(INTEGER id, INTEGER v)`, `OnA(INTEGER id, INTEGER v)`, `OnT(INTEGER id, STRING v)`) switch on the id to the right output; array outputs index by `id - base`.
- Input events forward with `GetLastModifiedArrayIndex()` for arrays.
- `Function Main`: `WaitForInitializationComplete(); RegisterDelegate(...)` ×3, then `atv.Initialize(IP_Address, Device_Name, Now_Playing, Debug);`.
- `#HELP_BEGIN … #HELP_END` holds a short join description and a pointer to `docs/JOINS.md`.
- `tools/build_module.ps1`:
  1. `dotnet build -c Release src/AppleTvIp.Crestron`;
  2. copy the `.clz` next to the `.usp` in a temp folder;
  3. run `SPlusCC.exe \rebuild <usp> \target series4`;
  4. fail on any line `Error` or a non-zero error total;
  5. copy `AppleTV-IP.clz` and `AppleTV-IP.usp` to `dist/`.

- [ ] **Step 1:** Write `tools/build_module.ps1`, and a first `.usp` with only `Status$` wired. Run `powershell -ExecutionPolicy Bypass -File tools/build_module.ps1`. Expected: "Total Error(s): 0". This proves the pipeline before the full file.
- [ ] **Step 2:** Write the full `.usp`. Run the script. Expected: 0 errors, 0 warnings. Then write a Core test, `Usp_declares_every_join_id`: it reads `simplplus/AppleTV-IP.usp`, extracts every numeric id used in the callbacks and input events, and checks they equal the set of `Joins` constants. This stops the C# and SIMPL+ from drifting apart.
- [ ] **Step 3:** Run `dotnet test AppleTvIp.sln`. Expected: all pass.
- [ ] **Step 4:** Commit (`feat(module): SIMPL+ wrapper and build script`), push.

### Task 5: Docs — join list, setup, README, notices

**Files:**
- Create: `docs/JOINS.md`, `docs/SETUP.md`
- Modify: `README.md`, `NOTICE.md`

- [ ] **Step 1:** `docs/JOINS.md`: every signal from the spec's table, with its direction, SIMPL type and a one-line meaning. The texts are the constraints' status and display texts, and the analog scales are given.
- [ ] **Step 2:** `docs/SETUP.md` is a Crestron version of the Q-SYS `docs/SETUP.md`. It covers:
  - commissioning (Sleep After Never, DHCP reservation, same subnet);
  - adding the module (copy `AppleTV-IP.clz` + `AppleTV-IP.usp` into the program folder or the user SIMPL+ folder; one module per Apple TV; parameters);
  - pairing, one-step and two-step (status texts);
  - storage (`/user/AppleTV-IP/`);
  - the status table;
  - Now Playing notes, plus carry-over items: SNTP required for the position; the "Pairing failed: …" text persists until AirPlay connects; never use the same credentials in two modules (they knock each other off); a wrong PIN 2 means redoing both PINs;
  - Debug output on the console.
- [ ] **Step 3:** `README.md`: status 1.0.0, install, tested-on (filled in by Task 6), development (build, tests, E2E, `tools/build_module.ps1`). `NOTICE.md` is unchanged apart from anything new.
- [ ] **Step 4:** Commit (`docs: join list, setup guide, README`), push.

### Task 6: On the RMC4 (needs the owner)

**Files:**
- Modify: `README.md` (Tested On), `spike/README.md` (append results)

The owner builds a bare SIMPL Windows program for the RMC4 with one `Apple TV IP` module: `IP_Address` `10.0.5.118`, `Now_Playing` 1, `Debug` 1. Every input goes to a test signal they can drive (an XPanel or Debugger). They compile it and load it to program slot 1. The builder runs the console over SSH with the owner typing the password (the Phase 0 runner pattern) and reads `/user/AppleTV-IP/` over SFTP.

- [ ] **Step 1:** Load and start. Expected: the error log shows one Notice with the version; Status `Not paired` (or `Connected` from earlier files, if copied).
- [ ] **Step 2:** Pair. The owner types PIN 1 and PIN 2 into `PIN$`. Expected: both pairings succeed, and `ls /user/AppleTV-IP/` shows `10_0_5_118.txt` and `10_0_5_118-airplay.txt`. Record the step 2 time from the console timestamps.
- [ ] **Step 3:** Remote keys, keyboard, apps (`App_Name$`, `Installed_App$`, `App_Count` = 106) and app launch.
- [ ] **Step 4:** Now Playing with **Apple Music**:
  - title, artist, album and genre appear, with non-ASCII titles showing correctly or as "?";
  - position and progress advance;
  - `NP_Next`, `NP_Repeat`, `NP_Shuffle`, `NP_Seek_Progress` and `NP_Play_Pause` all work.
- [ ] **Step 5:** Persistence and restart:
  - `progreset -p:1` restarts within the normal time, with no hang;
  - after a full `reboot`, it reconnects without PINs.
- [ ] **Step 6:** The error log has no entries from the module beyond the start Notice. Note the CPU load from `ramfree`/`cpuload`, if available.
- [ ] **Step 7:** Update the README Tested On table and `spike/README.md`. Commit (`test: module on the RMC4`), push.

### Task 7: Release 1.0.0

- [ ] **Step 1:**
  - Run `dotnet test AppleTvIp.sln`, the E2E filter and `tools/build_module.ps1`. Expected: all green, with `dist/` rebuilt from the final source.
  - Commit `dist/`.
- [ ] **Step 2:** After the owner approves, merge to `main`, tag `v1.0.0`, and push `main` and the tag to both remotes. Optionally create a GitHub release with `dist/AppleTV-IP.clz` and `dist/AppleTV-IP.usp` attached, as the Q-SYS repo did, only with the owner's go-ahead.
