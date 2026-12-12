# Apple TV to Crestron IP Plugin: design

Dec 11, 2026. Port of the Q-SYS Apple TV IP plugin 1.3.0 (`Yara162/Q-SYS-Apple-TV-IP`, tag `v1.3.0`) to Crestron 4-Series.

## Intent

Integrators who program Crestron in SIMPL Windows get the same thing Q-SYS integrators got: a free, open-source module that controls an Apple TV over the network, paired by PIN from the control system, with no bridge PC, no IR emitter and no Global Caché. It is dropped into a program like any other device module: one instance per Apple TV, wired to touch panel joins.

Success: on an RMC4 with firmware 2.8006.00323.01 and the same Apple TV 4K (A2737, tvOS 27.2.1) the Q-SYS plugin was confirmed on, every feature of Q-SYS 1.3.0 works, and it survives program loads and processor reboots without re-pairing.

## Goals

Feature parity with Q-SYS 1.3.0 (see `docs/SETUP.md` in the Q-SYS repo for the behaviour in detail):

- Discovery by IP address, or by Apple TV name over mDNS when the IP is blank.
- PIN pairing started from the program. With Now Playing on, two steps: PIN 1 of 2 pairs Companion, PIN 2 of 2 pairs AirPlay. If step 2 fails, the remote still works.
- Pairing keys kept on the processor, so a program load or reboot reconnects without re-pairing (about 0.5 s on Q-SYS). Unpair forgets them.
- Credentials as a pyatv-format string (`hex(ltpk):hex(ltsk):hex(atv_id):hex(client_id)`), readable and pasteable, so a pyatv or Q-SYS pairing can be moved over. A pairing in this form (about 275 characters) does not fit a SIMPL+ string output (255), so `Credentials_Out$` and `AirPlay_Credentials_Out$` carry a compact form, `atv1:` plus base64 fields (about 190 characters); `Credentials$` and `AirPlay_Credentials$` accept either form, and the files saved on the processor stay in pyatv's form.
- Remote: d-pad, Select, Menu, Home, Play/Pause, Previous, Next, skip back/forward 10 s, rewind and fast-forward (held), Volume up/down (held keys behave like the Apple TV remote), with available-control feedback from `_iMC`.
- Keyboard: type into the Apple TV's open text field; text-field-active feedback and current field text.
- Apps: up to 50 app slots, pre-filled from the installed apps in the same priority order as Q-SYS (TV, YouTube, Netflix, Plex, Disney+, Prime Video, HBO Max, Hulu, Paramount+, Peacock, Music, Spotify, then the rest), with assignments saved on the processor and a Refresh.
- Now Playing over AirPlay 2 / MRP: app, title, artist, album, genre, play state, position and duration with seek, repeat and shuffle, with its own connection status.
- Status text and code with the same meanings as Q-SYS (Connected, Discovering…, Not paired, Pair required, Wrong PIN, Connection lost retrying in N s, Apple TV not found, and so on), reconnect backoff 2, 4, 8, then every 30 s.
- On the Apple TV the pairing is listed as **Apple TV to Crestron IP Plugin** (pair-setup M5 name TLV; Q-SYS sends "The Q-SYS IP Plugin").

## Non-goals

- 3-Series processors. 4-Series only.
- Crestron Home drivers and SIMPL# Pro programs. This is a SIMPL Windows module.
- A demo program or touch panel. The deliverable is the module and a join list; the owner builds the demo program and test XPanel.
- New features beyond Q-SYS 1.3.0 (album art, IR fallback, AirPlay streaming, Siri).
- Phase 7 robustness work from the Q-SYS build plan, beyond what the port gets for free. It stays a separate later effort for both platforms.

## Anti-goals

- Anything that needs a PC, bridge or cloud service at run time.
- Blocking the SIMPL+ / logic thread: a slow pairing or a dead Apple TV must never stall the rest of the program.
- Losing the pairing on a program load.
- A module that throws or floods the error log when the Apple TV is off or unplugged. It should sit in "Apple TV not found" / "Connection lost, retrying" quietly.

## Constraints

- **Runtime:** SIMPL# library on .NET Framework 4.7.2 (the only target SIMPL+ can call; .NET 6 SIMPL# libraries are not usable from SIMPL+). Built with the `dotnet` CLI and Crestron's SIMPL# SDK NuGet package, producing a `.clz`.
- **Crypto:** BouncyCastle (`BouncyCastle.Cryptography`, MIT), chosen over porting the Lua crypto. It ships inside the `.clz` (or alongside it, if Crestron's loader requires that; see Phase 0).
- **Toolchain on the dev PC:** .NET SDK 8 and 10, SIMPL Windows, SIMPL+ compiler (`SPlusCC.exe`), VT Pro-e, Toolbox. The C# builds and tests from the command line; SIMPL+ compiles with `SPlusCC.exe` targeting Series 4.
- **Hardware:** RMC4, firmware 2.8006.00323.01; Apple TV 4K A2737 on tvOS 27.2.1, same subnet.
- **Repos:** `Crestron-Apple-TV-IP` on GitHub (public, remote `github`) and Forgejo (private, remote `forgejo`); push to both. `core.autocrlf` is off in the clone; add a `.gitattributes` with `* text=auto eol=lf` (and `*.usp`, `*.ush` as `eol=crlf` if SIMPL+ needs it).
- **Licence:** MIT, copyright (c) 2026 YZ, SmartSpaces, like the Q-SYS repo. `NOTICE.md` credits BouncyCastle, and pyatv and srptools as references.

## Approaches considered

All approaches share the outer shape: protocol work in a SIMPL# library, wrapped in a SIMPL+ module. Pure SIMPL+ cannot do the crypto; Crestron Home and SIMPL# Pro are not what SIMPL Windows integrators drop in.

| | Crypto source | Trade-off |
| --- | --- | --- |
| **A (chosen)** | BouncyCastle for ChaCha20-Poly1305, X25519, Ed25519, HKDF-SHA512; own HAP SRP-6a on `System.Numerics.BigInteger` | Less code to own, audited, fast (pairing about a second rather than 12). Costs a multi-MB DLL in the `.clz` and a check that Crestron's runtime loads it. |
| B | Hand-port the Lua crypto (~2,000 lines) to C# | No dependency, small `.clz`, proven code; but more to keep correct, and its main reason (the Q-SYS 200,000-instruction cap) does not exist on Crestron. |

The owner picked A. If Phase 0 shows BouncyCastle will not load on the RMC4, fall back to B for whichever primitives fail.

## Architecture

```
SIMPL Windows program
  └─ AppleTV-IP.usp  (SIMPL+ wrapper: signals, parameters, threading glue)
       └─ AppleTvIp.Crestron.dll  (SIMPL# library, .clz, net472)
            ├─ Crestron adapters: sockets, timers, files, logging, SIMPL+ facade
            └─ AppleTvIp.Core  (no Crestron references; netstandard2.0)
                 ├─ Crypto: BouncyCastle wrappers, HAP SRP-6a
                 ├─ Codecs: TLV8, OPACK, Companion frames, binary plist, protobuf
                 ├─ Net: mDNS
                 ├─ Companion: pairing, session, credentials, keyboard (RTI)
                 ├─ AirPlay: HAP framing, HTTP/RTSP, data stream, MRP, now-playing model
                 └─ Controller: state machine, apps, now playing (ported from src/plugin/)
```

- **Core** holds every protocol and controller behaviour and is built for `netstandard2.0`, so the same assembly runs on the RMC4 (net472/Mono) and in tests on .NET 8. It talks to the outside world only through small interfaces (TCP connection, UDP for mDNS, timer/scheduler, clock, file store, logger) so tests can fake them, as the Q-SYS `tests/qsys/fake.lua` did.
- **Crestron library** implements those interfaces on 4-Series and exposes one SIMPL+-friendly class per module instance: methods for inputs, delegates or events for outputs, `ushort` and `string`/`SimplSharpString` types only.
- **SIMPL+ wrapper** declares the signals and parameters below, forwards them, and registers the output callbacks. It does no protocol work.
- **Threading:** each module instance runs its protocol work on its own serialized work queue (one item at a time, like the Q-SYS `runtime/worker`), off the SIMPL+ thread. Input calls from SIMPL+ only enqueue and return. Output updates are raised from the worker; the SIMPL+ wrapper handles them the usual way.
- **Port mapping:** each Lua module maps to one C# class of the same responsibility (`codec/opack.lua` → `Codec/Opack.cs`, `plugin/controller.lua` → `Controller/AppleTvController.cs`, and so on). Behaviour, constants and message shapes are taken from the Lua, not rewritten from pyatv, since the Lua is what was confirmed on hardware. Lua-only machinery is dropped: `task.lua` slicing, `fe25519*`, `x25519`, `ed25519`, `sha512`, `bigint`, `aead`, `hkdf`, the vendored plc code, `tools/gen_fe25519.py`, the Core probes and `sim_core.lua`.
- **Storage:** files under the processor's `/user/AppleTV-IP/` folder, same names and formats as Q-SYS `media/AppleTV-IP/` (`<key>.txt` Companion credentials, `<key>-airplay.txt` AirPlay credentials, `<key>-apps.txt` app slot assignments), keyed the same way as Q-SYS `storage_key()`.

## Module interface (join list)

This list goes into `docs/JOINS.md` with a description per signal; it is what the owner builds the demo program and XPanel from. Digital inputs act on the rising edge unless marked *held* (press on rise, release on fall).

**Parameters:** `IP_Address` (string; blank = find by name), `Device_Name` (string; used when IP is blank), `Now_Playing` (on/off), `Debug` (on/off).

**Setup**

| Inputs | Outputs |
| --- | --- |
| `Pair`, `Unpair`, `PIN$` | `Connected`, `Status$`, `Status_Code` (analog, Q-SYS codes: 0 OK, 1 Compromised, 2 Fault, 3 Not present, 4 Missing, 5 Initializing) |
| `Credentials$`, `AirPlay_Credentials$` (paste a pairing in) | `Credentials_Out$`, `AirPlay_Credentials_Out$`, `Device_Name_Out$`, `PIN_Needed` |

**Remote**

| Inputs | Outputs |
| --- | --- |
| *held:* `Nav_Up`, `Nav_Down`, `Nav_Left`, `Nav_Right` (SIMPL+ reserves `Left` and `Right` as function names, so all four arrows carry a `Nav_` prefix), `Select`, `Menu`, `Home`, `Play_Pause`, `Volume_Up`, `Volume_Down`, `Rewind`, `Fast_Forward` | `Avail_Play`, `Avail_Pause`, `Avail_Next`, `Avail_Previous`, `Avail_Fast_Forward`, `Avail_Rewind`, `Avail_Volume`, `Avail_Skip_Forward`, `Avail_Skip_Back` |
| `Previous`, `Next`, `Skip_Back`, `Skip_Forward` | |

**Keyboard**

| Inputs | Outputs |
| --- | --- |
| `Keyboard_Set$` (replace the field's text), `Keyboard_Append$` (add characters, for panel on-screen keys), `Keyboard_Backspace`, `Keyboard_Clear` | `Keyboard_Active`, `Keyboard_Text$` |

**Apps**

| Inputs | Outputs |
| --- | --- |
| `App_Launch[1..50]`, `App_Slot$[1..50]` (app name or bundle ID to assign; `-` keeps the slot empty; blank leaves it to pre-fill), `Refresh_Apps` | `App_Name$[1..50]` (what each slot holds), `Installed_App$[1..50]` (installed apps, in pre-fill order, so a panel can offer a picker), `App_Count` (analog, installed apps) |

At program start the saved assignments in `<key>-apps.txt` win: `App_Slot$` values that arrive before the module has finished initializing are ignored, so a fixed string wired to `App_Slot$` does not overwrite a saved choice on every load. A value that arrives after that is applied and saved.

**Now Playing** (only active with `Now_Playing` on)

| Inputs | Outputs |
| --- | --- |
| `NP_Play_Pause`, `NP_Previous`, `NP_Next` (sent over AirPlay/MRP, as Q-SYS does), `NP_Repeat` (cycle), `NP_Shuffle` (toggle), `NP_Seek` (analog, seconds), `NP_Seek_Progress` (analog 0–65535, same scale as `NP_Progress`, so a panel slider can drive it directly) | `NP_Connected`, `NP_Status$`, `NP_App$`, `NP_Title$`, `NP_Artist$`, `NP_Album$`, `NP_Genre$`, `NP_State$`, `NP_Playing`, `NP_Position` and `NP_Duration` (analog, seconds), `NP_Position_Text$`, `NP_Duration_Text$` (m:ss / h:mm:ss), `NP_Progress` (analog 0–65535, for a gauge), `NP_Repeat_State` (analog 0 off, 1 one, 2 all), `NP_Shuffle_On` |

The Remote inputs keep sending Companion keys and `_mcc` commands; the `NP_` transport inputs send MRP commands like the Q-SYS Now Playing page, so the Q-SYS E2E scenario 6 checks carry over unchanged.

## Hardware loop

The owner sets up key-based SSH access to the RMC4 for this PC. The builder loads files over SFTP and reads the console and error log over SSH directly. SIMPL Windows only compiles from its own window, so the owner builds and compiles each host `.smw` (a bare program with the module, no panel needed), using the wiring the builder gives for that phase. Phase 0 can use a SIMPL# Pro `.cpz` for the parts that don't depend on SIMPL+ (BouncyCastle, sockets, files, timing), since it builds from the command line; the SIMPL+-to-library check then rides on the first Phase 3 program.

## Testing

- **Test data:** the expected values in Q-SYS `tests/vectors/*.lua` (from pyatv's own libraries) are converted once to JSON under `tests/vectors/` by a small script run under WSL Lua 5.3, so the C# tests check against the identical data. `tools/gen_vectors.py` and `tools/gen_mrp_capture.py` are carried over for regeneration.
- **Unit tests:** xUnit on .NET 8 against Core, one test file per Lua test file, covering the same cases (crypto vectors including SRP transcripts, codecs, pairing, session, keyboard, apps, MRP and the now-playing model, controller behaviour against fakes).
- **End to end:** `tests/e2e/fake_atv.py` (pyatv's server-side code, Companion + AirPlay receiver) is reused unchanged, driven by a .NET 8 console host that runs Core over real sockets and replays the Q-SYS E2E scenarios.
- **On hardware:** the acceptance list is what Q-SYS 1.3.0 was confirmed on: discovery by IP, pairing (both steps), Pair/Unpair, name shown on the Apple TV, reconnect after program load and after processor reboot, every remote key including holds, keyboard, app launch and pre-fill, Now Playing with Apple Music. Plus: discovery by name (untested on Q-SYS), and an overnight run checking CPU and memory on the RMC4.

## Build order

0. **Spike on the RMC4 (throwaway).** A minimal SIMPL# library + SIMPL+ stub that, on the RMC4: loads BouncyCastle and runs one X25519, Ed25519 sign/verify and ChaCha20-Poly1305 seal; times an SRP-6a 3072-bit client step on `BigInteger`; opens a TCP socket to the Apple TV's Companion port; sends and receives an mDNS query on 224.0.0.251:5353; writes and reads a file under `/user/`. Settles: how BouncyCastle must be packaged, whether `System.Net.Sockets` works or Crestron's socket classes are needed, and the real pairing time.
1. Repo scaffold, `.gitattributes`, solution, vectors converted, crypto wrappers + SRP + codecs passing the vectors.
2. Companion: mDNS, pairing, session, credentials, controller remote/apps/keyboard; E2E Companion scenarios pass.
3. Crestron library + SIMPL+ module; on the RMC4: pairing, remote, apps, keyboard.
4. AirPlay / Now Playing; E2E AirPlay scenarios pass; on the RMC4: two-step pairing and Now Playing.
Order change (Dec 11, 2026, owner): AirPlay / Now Playing (step 4) is built before the Crestron library and SIMPL+ module (step 3), so the module wraps a controller that already has Now Playing. Plan: `docs/superpowers/plans/2026-12-11-now-playing.md`.

5. `README.md`, `docs/SETUP.md` (Crestron version), `docs/JOINS.md`, `NOTICE.md`, `dist/` with the built `.clz` and `.usp`, release tag on both remotes.

## Calls made in the design (owner to check)

- Version starts at **1.0.0** for the Crestron module, rather than continuing 1.3.0.
- SIMPL symbol name **Apple TV IP** in a **Smart Spaces WI** category, matching Q-SYS; "Apple TV to Crestron IP Plugin" is the name on the Apple TV and the product name in the README.
- 50 fixed app slots, assigned through `App_Slot$` inputs, since SIMPL+ cannot size signal arrays from a property.
- Keyboard as set/append/backspace/clear string joins instead of Q-SYS's on-screen key buttons; a panel's keyboard feeds `Keyboard_Append$`.
- Storage in `/user/AppleTV-IP/` with the Q-SYS file formats.
- `Installed_App$[1..50]` outputs so a panel can offer an app picker, and saved app assignments win over `App_Slot$` values sent at program start.
- Now Playing transport (`NP_Play_Pause`, `NP_Previous`, `NP_Next`) goes over AirPlay/MRP as on Q-SYS, separate from the Remote keys; `NP_Seek_Progress` on the 0–65535 scale alongside `NP_Seek` in seconds.

## Left to the builder

- Class and file names inside Core, the exact interfaces, and the worker queue implementation.
- ~~Whether to use `System.Net.Sockets` or Crestron's socket classes~~ Settled by the Phase 0 spike (Dec 11, 2026): `System.Net.Sockets` works on the RMC4 for TCP and for multicast mDNS. See `spike/README.md`.
- How BouncyCastle is packaged with the `.clz`: the Phase 0 spike showed it loads and runs when shipped inside a `.cpz`; loading from a SIMPL+ module's `.clz` is confirmed with the first Phase 3 program.
- Text encoding between C# strings and SIMPL+ serials (app names like "Disney+" and non-ASCII titles must display correctly on a panel).
- SIMPL+ details: `#CATEGORY`, help text, how parameters and string lengths are declared.
