# RMC4 spike (throwaway, Phase 0)

A SIMPL# Pro program that checks, on a real 4-Series processor, what the PC tests cannot: that `AppleTvIp.Core` and BouncyCastle load and run under Crestron's runtime, that the network calls the module needs work, and how long pairing takes.

## Build

```
dotnet build -c Release spike/AppleTvIp.Spike
```

Output: `spike/AppleTvIp.Spike/bin/Release/net472/AppleTvIp.Spike.cpz` (about 11 MB; carries `AppleTvIp.Core.dll` and `BouncyCastle.Cryptography.dll`).

## Run

Load the `.cpz` into a program slot, then at the console:

```
atvspike <apple-tv-ip>
```

It prints one `PASS`/`FAIL` line per check, with milliseconds:

1. ChaCha20-Poly1305, RFC 8439 §2.8.2
2. X25519, RFC 7748 §6.1
3. Ed25519, RFC 8032 test 1 (sign and verify)
4. SRP-6a, all six srptools transcripts, including leading-zero A and S (the pairing math; PC time: 42 ms each)
4b. HKDF-SHA512, a pyatv `hkdf_expand` vector (runs on the platform's own HMAC-SHA512)
4c. SRP ModPow timing, one transcript under `System.Numerics` and under BouncyCastle (check 4 now runs the BouncyCastle default). RMC4 result pending until Task 11
5. TCP connect to the Apple TV's Companion port 49153 with `System.Net.Sockets` (and the port mDNS reports, if different)
6. mDNS query for `_companion-link._tcp` to 224.0.0.251:5353 from an ephemeral port, QU bit set, with `System.Net.Sockets`
7. Write and read back `/user/AppleTV-IP/spike.txt`

## Results

Run Dec 11, 2026 on an RMC4, firmware 2.8006.00323 (Oct 30 2026), loaded into program slot 1 with `progload -p:1`. The program registered and started cleanly, and the error log shows nothing from it.

```
atvspike 10.0.5.118   (Living room Apple TV)
PASS 1 ChaCha20-Poly1305 RFC 8439 (88 ms)          first call, includes JIT
PASS 2 X25519 RFC 7748 6.1 (49 ms)
PASS 3 Ed25519 RFC 8032 test 1 (145 ms)
PASS 4 SRP srptools transcripts (27236 ms) 6 transcripts, slowest 4660 ms
PASS 4b HKDF-SHA512 pyatv hkdf_expand (10 ms)
PASS 6 mDNS _companion-link._tcp (3083 ms) 3 replies, companion named: True, SRV port: 51353
FAIL 5 TCP connect 10.0.5.118:49153 (86 ms) Connection refused
FAIL 5b TCP connect 10.0.5.118:51353 (5 ms) Connection refused
PASS 7 file under /user/ (49 ms) user/AppleTV-IP/spike.txt

atvspike 10.0.8.125   (Bedroom Apple TV)
PASS 1 ChaCha20-Poly1305 RFC 8439 (0 ms)
PASS 2 X25519 RFC 7748 6.1 (19 ms)
PASS 3 Ed25519 RFC 8032 test 1 (25 ms)
PASS 4 SRP srptools transcripts (27079 ms) 6 transcripts, slowest 4577 ms
PASS 4b HKDF-SHA512 pyatv hkdf_expand (0 ms)
PASS 6 mDNS _companion-link._tcp (3001 ms) 3 replies, companion named: True, SRV port: 49153
PASS 5 TCP connect 10.0.8.125:49153 (5 ms) connected
PASS 7 file under /user/ (1 ms) user/AppleTV-IP/spike.txt
```

### What this settles

- **BouncyCastle and Core run on the RMC4** when shipped inside the program archive, and give the same answers as the PC (all crypto checks pass, including every SRP transcript and HKDF on the platform's own HMAC-SHA512). Shipping BouncyCastle inside a SIMPL# *library* (`.clz`) loaded from SIMPL+ is still to be confirmed with the first Phase 3 program.
- **`System.Net.Sockets` works:** TCP connects to an Apple TV, and a UDP multicast mDNS query from an ephemeral port gets answers from all three Apple devices on the network. Crestron's own socket classes are not needed.
- **Pairing math is slower than hoped:** one SRP step takes about 4.6 s on the RMC4 (42 ms on the PC; about 12 s on the Q-SYS Core in Lua). A one-step pairing then takes about 5 s and the two-step (Now Playing) pairing about 10 s. It runs on a worker, so nothing else stalls, but it is worth speeding up in Phase 2 (for example BouncyCastle's `BigInteger.ModPow` instead of `System.Numerics`).

### Still open

- **Living room Apple TV (the test unit) was never tried on its real port.** A proper mDNS decode afterwards showed it is `AppleTV14,1` (the A2737 from the Q-SYS tests) at 10.0.5.118 with Companion on port **49437**; 49153 is the Bedroom Apple TV's (`AppleTV6,2`) and 51353 was the iPad's. The spike took the SRV port from whichever device answered last. TCP itself works on the RMC4 (the Bedroom Apple TV connected); Phase 2's mDNS code reads the port per device, and its first hardware run connects to the Living room Apple TV.
- **The file went to a relative path.** `Directory.GetApplicationRootDirectory()` returned an empty string, so `spike.txt` was written to `user/AppleTV-IP/` relative to the program's working directory, not necessarily `/user/AppleTV-IP/`. Phase 3 must find the right absolute path for files that survive program loads, and check it over SFTP.

## Phase 2 re-run (Dec 11, 2026): SRP on BouncyCastle

Same RMC4, check `4c` added (one srptools transcript under each ModPow implementation). Run twice; second pass (warm):

```
PASS 4  SRP srptools transcripts (22260 ms) 6 transcripts, slowest 3726 ms     (BouncyCastle default)
PASS 4c SRP ModPow System vs BouncyCastle (8648 ms) System 4912 ms, BouncyCastle 3735 ms
```

BouncyCastle is about 25 % faster than `System.Numerics` on the RMC4 (on the PC it was about 5x on .NET Framework). One pairing step is about 3.7 s, so a one-step pairing takes about 4 s and the two-step Now Playing pairing (Phase 4) about 8 s; it runs on a background thread. Further speed-up (for example a fixed-base table for g^x) is possible later if wanted.

Checks 5 and 5b failed again for the spike's own reason: it tries port 49153 and the SRV port of whichever device answered last (here the iPad's 51495), not the Living room Apple TV's 49437. The controller reads each device's own port; see Phase 2 below.

## Phase 2 hardware checks from the PC (Dec 11, 2026)

`tools/AppleTvIp.Cli` against the Living room Apple TV (AppleTV14,1, 10.0.5.118, Companion port 49437):

- Discovery by IP, PIN pairing (0.34 s on the PC), `Connected` about 0.4 s later; the Apple TV lists **Apple TV to Crestron IP Plugin** under Settings > Remotes and Devices.
- 106 installed apps read; slots pre-filled priority-first (TV, YouTube, Netflix, Plex, Disney+, ...); opening TV and Disney+ from their slots worked; the availability flags follow playback.
- Typing reached an open search field; the keyboard went inactive when the field closed.
- Restart: connected from the saved pairing without a PIN.
- Discovery by name only (no IP): a multicast query found it and connected.
- A dropped connection retried after 2 s and reconnected.
- Finding: the Apple TV keeps one session per pairing. Two clients with the same credentials knock each other off every couple of seconds, so the same credential string must not be used by two modules.

## Now Playing on the Living room Apple TV (Dec 11, 2026)

`tools/AppleTvIp.Cli --ip 10.0.5.118 --now-playing` from the PC:

- Two-step pairing: `Pairing… enter PIN 1 of 2` → PIN typed → Companion paired (0.15 s) → `Pairing… starting step 2 of 2` → AirPlay control link on port 7000 → `Pairing… enter PIN 2 of 2` → PIN typed → AirPlay paired (0.13 s); both credential files saved.
- The remote reconnected, then the AirPlay session (pair-verify, events link, data link, MRP startup) was ready about 0.1 s later; Now Playing status `Connected`.
- Now Playing showed *Severance* in the TV app: `Playing 12:49/42:41`, the position advancing each second.
- `np seek 780` jumped to 13:00; `np play` paused (`Paused`) and resumed.
- Restart: both pairings reused without a PIN; the remote `Connected` 0.7 s after start, Now Playing `Connected` 0.09 s later, showing the episode at once.
- Observed: while paused, the position showed 13:00 (the last position the Apple TV reported, at the seek) rather than about 13:21; the Apple TV appears not to send a fresh elapsed time on pause.

## The shipped module on the RMC4 (Dec 13, 2026)

`AppleTvIp.ModuleHarness` (a SIMPL# Pro program built with `dotnet`) loads `AppleTV-IP.dll`
unpacked from `dist/AppleTV-IP.clz` (same SHA-256 as the shipped file) and calls it as the SIMPL+
wrapper does: `Initialize(ip, "", 1, 1)`, then `Digital` / `Analog` / `Text` with the join ids,
printing every output. Driven from the console with `atv start|press|set|text|show`. RMC4 on
2.8006.00323.01, Living room Apple TV (10.0.5.118).

| Check | Result |
|---|---|
| Discovery by IP | found Living room Apple TV on Companion port 49684 (it had moved from 49437) |
| Two-step PIN pairing | both steps paired; both credentials outputs are 192 characters (`atv1:` form) |
| Storage folder | `/user/AppleTV-IP/` holds `10_0_5_118.txt`, `10_0_5_118-airplay.txt`, `10_0_5_118-apps.txt` |
| Remote and apps | `Connected`; `App_Count` 106; slots filled priority-first; one name shows as `GOLF?` (character mapping) |
| Now Playing, TV app | *Severance*: title, state, position, duration, progress and their texts update every second |
| Seek on the progress scale | `NP_Seek_Progress` 32768 seeked to 28:53 of 57:45 |
| Play/pause (AirPlay) | paused, then resumed |
| Apple Music | title, artist, album, genre; `NP_Next` changed track; `NP_Repeat` read 2, 1, 0; `NP_Shuffle` 1, 0 |
| App launch, keys | `App_Launch[2]` opened YouTube; Home, a tapped Right, a held Right (continuous scroll on release timing) and Left all acted on the TV (seen by the owner) |
| Keyboard | `Keyboard_Active` 1 on a search field; set, append, backspace, clear all reflected in `Keyboard_Text$` |
| `progreset -p:1` | outputs cleared on stop; after start, remote and Now Playing reconnected with no PIN |
| Full reboot (`reboot`) | after the processor restarted, remote and Now Playing reconnected with no PIN |
| Error log | only `AppleTV-IP[10.0.5.118]: module 1.0.0 started` notices |

Not covered here: the SIMPL+ wrapper itself (signal wiring in a compiled SIMPL program, strings
through SIMPL signals, error-log noise from unconnected outputs). With Debug on, the console log
shows "…" in status lines as "&"; the `Status$` output itself carries "...".

## The SIMPL+ module in a compiled SIMPL Windows program (Dec 13, 2026)

`spike/simpl-test/AppleTV-IP-Module-Test.smw`: a bare RMC4 program with the `Apple TV IP`
symbol (IP `"10.0.5.118"`, Now_Playing On, Debug On), 35 named test signals and the other inputs
tied off. Compiled in SIMPL Windows 4.32 and loaded into slot 1; driven with `SETSIGNAL` and read
with `MDBGSIGNAL` from the console.

| Check | Result |
|---|---|
| Start-up | `module 1.0.0 started` (SimplPlus[App01]); connected from the saved pairing with no PIN |
| Now Playing | `NP_Connected` 1; title, state, position text, position and progress update every second |
| App slots | `App_Count` 106; `App_Slot$[1]` = "Netflix" set `App_Name$[1]`; `App_Launch[1]` opened it |
| Keys | Home and Up pulses, Right held 2 s: all acted on the TV (seen by the owner) |
| Unpair | both credentials outputs cleared, `Status$` "Not paired", only the apps file left in `/user/AppleTV-IP/` |
| Pair through `PIN$` | PIN 1 then PIN 2; both pairings saved (192-character outputs, 275-byte files); reconnected; slot 1 kept "Netflix" |
| Error log | only the start notice: nothing from unconnected outputs, no module errors |

Found here: `NP_Title$`, `NP_Artist$` and `NP_State$` were re-sent every second with unchanged
values (each one a change event in SIMPL). And SIMPL Windows' first compile on a clean folder failed
at `AppleTvModule atv;` (line 126, "Statement outside of function scope"); it compiled once
`SPlsWork` held the files a standalone `SPlusCC` compile generates.

Follow-up the same day: the first-compile failure came from mixing a standalone `SPlusCC` work
folder with SIMPL Windows' own compile, and from `dist/` lacking the `.ush`. A clean folder holding
only the program and the three shipped files (`.clz`, `.usp`, `.ush`) compiled in SIMPL Windows with
no errors (`spike/simpl-clean/`), with the change-only outputs build.

