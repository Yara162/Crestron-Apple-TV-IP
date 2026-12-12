# Phase 2 carry-over for Phases 3 and 4

Dec 11, 2026. Items the Phase 2 task reviews and the final whole-branch review deferred, with the reviewer's triage. Phase 3 (SIMPL+ module) and Phase 4 (AirPlay / Now Playing) plans should pick these up.

## Decided by the owner

- **Fall back to the saved pairing after an abandoned pairing (I3).** Decided Dec 11, 2026: yes. Built in the Now Playing plan, Task 1 (`docs/superpowers/plans/2026-12-11-now-playing.md`). After "Wrong PIN", "Pairing interrupted" or a PIN never typed, the module stops (as Q-SYS does) even when the saved credentials still work, until someone re-pairs or reloads. Proposed: reconnect with the saved credentials about 30 s after a pairing ends without new ones, and time out the pairing steps (about 15 s for PS M2, a few minutes for the PIN).

## Phase 3 (SIMPL+ module, on the RMC4)

- **Storage path:** `Directory.GetApplicationRootDirectory()` returned "" on the RMC4, so files went to a relative `user/AppleTV-IP/`. Find the absolute path that survives program loads; check over SFTP; save twice and reboot to exercise `File.Replace` on Mono/ARM.
- **Dead connection in Ready (M2):** small writes to a powered-off Apple TV succeed into the kernel buffer; detection waits for TCP retransmission. Add a reply timeout on `_mcc` / `_launchApp` or an idle probe (e.g. every 60 s).
- **UDP endpoint never reopened (M3):** if the receive thread exits, the catch-all swallows it silently and discovery stays "not found" until Stop/Start. Log in the catch-all; close and reopen the endpoint on each not-found cycle. Also log/back off a persistent UDP `SocketException` (it spins about 100 Hz).
- **App slots before the app list (M4):** `AppSlots.Assign` rejects everything before `SetList`, even an exact bundle id; decide whether to accept bundle ids early or hold the value. The startup window that ignores `App_Slot$` until initialised lives in the SIMPL+ wrapper.
- **`App_Count` (M5):** the view only gets `InstalledApps` capped at the slot count (50); the real Apple TV has 106 apps. Add an uncapped count to `IControllerView`.
- **Re-sent identical credentials (M6):** `SetCredentials` reconnects even when the text matches the current credentials; SIMPL+ re-raises string inputs. Ignore input that formats to the current credentials.
- **Text encoding (M7):** status texts use "…" and Apple TV names often use "’"; SIMPL+ strings are 8-bit. Map "…" to "..." in the wrapper and normalise "’" to "'" when matching names.
- **Log volume (M8):** about 4 discovery lines every 21 s while the Apple TV is missing; the wrapper's `ILog` must be debug-gated or go to the console, not the RMC4 error log.
- **Credentials output:** `Credentials_Out$` carries the long-term secret key; never log it or show it on a panel by default.
- **Same pairing in two places:** the Apple TV keeps one session per pairing; two modules with the same credentials knock each other off (the controller now backs off 2/4/8/30 s and logs a hint). Say so in `docs/SETUP.md`.
- **Undefined `_mcF` bits:** the real Apple TV sent 463 (0x1CF, bits 0x40/0x80 undefined). Mask to the known `MediaFlags`; the `(int)` cast also truncates large values.
- **Stop:** leaves Status "Connected"/Ok while Connected is false; decide what the wrapper shows on program stop.
- **"Pair required" after a power cut:** pair-verify maps any error TLV to "Pair required" with no retry. Power-cycle the Apple TV and the RMC4 together to check it never reports a transient error; if it can, retry every few minutes.
- **Multicast discovery by name on the RMC4's Control Subnet:** untested; the UDP socket binds any address. Configuring by IP is unaffected.
- **Flaky test:** `SocketTests` asserts process-wide `ActiveThreads` exactly (`before + 1`) and failed once on net472 when run alongside other socket tests; use an xUnit collection or `>=`.
- **Pairing speed:** one SRP step takes about 3.7 s on the RMC4 (BouncyCastle; System.Numerics 4.9 s). A fixed-base table for g^x could cut it further if wanted.

## Smaller items (fine for now; fix when touching the code)

- mDNS: label length bytes with 0x40/0x80 bits accepted (Lua parity); `Parse(null)` throws `NullReferenceException`; dotted instance names break the rare SRV re-query (put in docs); SRV re-query path untested.
- Pairing: "SRP failed" where Lua says "invalid B"; `PairingMessages` lives in `PairingException.cs`; `FakeAppleTvSide.SetupM6` after a rejected PIN fails obscurely; repeated PV/PS M2 frames could race the background step (needs a misbehaving peer; self-heals).
- Session: `OnMessage` not called for a non-dict message; a few tolerance paths untested.
- Tests: thin "ignored while not connected" and "no text field" controller tests; dead `_slots` null check and unused variables in `AppleTvController.Commands.cs`; E2E restore-before-connect check is weak; `E2EFact` computes the repo root at discovery; `setup_e2e.ps1` uses bare `python`.
- CLI: `apps` numbers the installed list though `launch` takes a slot number; bad `--mdns-port` gives a stack trace.
- `spike/README.md` check 4 still says "PC time: 42 ms" (now BouncyCastle).

## From the Now Playing phase (Dec 11, 2026)

For the SIMPL+ module phase:

- **RMC4 acceptance still owed:**
  - two-step pairing and Now Playing run on the RMC4 itself (so far only from the PC);
  - Apple Music with `np next`, repeat and shuffle on the real Apple TV;
  - the step-2 pairing time on the RMC4 (SRP about 3.7 s).
- **Crestron `ITcpConnection` must implement `LocalAddress`.** Without it, every AirPlay connect fails with "no local address" and retries forever.
- **Analog range:** `NP_Position`/`NP_Duration` are 0–65535 analog joins; clamp in the wrapper (live streams, long content).
- **Clock:** the position mixes the RMC4's clock with the Apple TV's. Document that SNTP is required, and log a warning when a freshly re-anchored timestamp differs from local time by more than about 5 s.
- **Refused AirPlay pair-verify** (any non-200) stops Now Playing until Companion reconnects (Lua parity). Consider a slow retry (about 5 min) except for a real "Pair required" TLV error.
- **Sticky "Pairing failed: …":** while old AirPlay credentials are retried after a failed step 2, it masks "Connecting…" and "Lost, retrying…" until AirPlay is ready, or Pair, Unpair or new credentials. Document it in the module help.
- **Tests to add once the wrapper exists:**
  - an exception-injection test for `NpGuard` with a throwing view;
  - Stop/Unpair during `PairingAirPlay`;
  - pass a copy of `NowPlayingView` to the view, or document "don't mutate".
- **Overnight RMC4 run:**
  - measure `DataStreamReader.Push`'s whole-buffer copy on large frames;
  - check whether AirPlay reconnect attempts every 30 s while the Apple TV sleeps keep it awake or wake the TV over CEC.
- **UX choice for the owner:** a wrong PIN 2 means redoing both PINs, which leaves an extra Companion pairing on the Apple TV (Lua parity).

