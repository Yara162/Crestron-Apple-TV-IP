# Tuesday (Dec 15, 2026): what is left to test after 1.0.0

1.0.0 is released. Everything below was not checked on hardware, or was found and deferred.
Test setup that worked: the bare program in `spike/simpl-program/` (compile it in SIMPL Windows
with the three `dist/` files beside it), driven from the RMC4 console with `SETSIGNAL <n> <value>`
and read with `MDBGSIGNAL -S:ON|SYNC <n> ...` (signal numbers: the compiled `.sig`).

## Quick checks with the test program (an hour)

- [ ] **Outputs only on change.** Load the 1.0.0 build and watch `NP_Title$`, `NP_Artist$`,
      `NP_State$` while something plays: each should appear once per real change, not every second.
- [ ] **Category.** In SIMPL Windows, the symbol shows under **Custom** next to Crestron's
      AppleTV 4th Generation CEC module.
- [ ] **Keyboard through SIMPL.** Open a search field; `Keyboard_Set$`, `Keyboard_Append$`
      (with a leading space), `Keyboard_Backspace`, `Keyboard_Clear`; `Keyboard_Active`, `Keyboard_Text$`.
- [ ] **Seek through SIMPL.** `NP_Seek` (seconds) and `NP_Seek_Progress` (0-65535) while playing.
- [ ] **Wired pairing at load (review I1).** Wire a constant `Credentials$` (the `atv1:` string from
      `Credentials_Out$`), reload the program: it should connect once, with no reconnect flash and no
      rewrite of `/user/AppleTV-IP/10_0_5_118.txt` (check the file time over SFTP).
- [ ] **Pairing edge cases.** A wrong PIN, no PIN for 5 minutes, Pair pressed twice: each should
      fall back to the saved pairing (or "Not paired") within about 30 s, with readable `Status$`.

## With a panel or XPanel

- [ ] **Text on a panel.** A title with é, ’, “ ” and an emoji: é shows, curly quotes and dashes become
      plain ASCII, the emoji becomes "?". A 300-character title ends in "...".
- [ ] **Held keys from a real button** (momentary): hold Right / Volume Up, release, no stuck key.
- [ ] **Panel-typed text** through `Keyboard_Append$` from on-screen keys.

## Bigger scenarios (not yet tried anywhere on hardware)

- [ ] **Two modules in one program** (Living room and Bedroom Apple TVs): separate pairings and files,
      no cross-talk, both reconnect after `progreset`.
- [ ] **Find by name**: `IP_Address` blank, `Device_Name` "Living room Apple TV".
- [ ] **Apple TV reboot / power loss / new IP address** while the program runs: reconnects on its own;
      with a name instead of an IP, follows the new address.
- [ ] **Overnight soak**: Apple TV asleep for hours; AirPlay retries must not wake it; morning
      reconnect; error log stays quiet (at most 5 module errors an hour).
- [ ] **Error log path**: force an error (e.g. pull the Apple TV's network mid-pairing) and check the
      error log gets an `AppleTV-IP[10.0.5.118]:` line, never credentials.
- [ ] **Network time (SNTP)** off vs on: Now Playing position doesn't drift.

## Known small things to decide on (deferred, not bugs that block use)

- [ ] With Debug on, the console shows "…" as "&" in status lines (`Status$` itself is fine).
- [ ] `AppleTvModule` error-log lines have no module label and no rate limit (review M6).
- [ ] Re-sending the same AirPlay pairing clears a pending step-2 error message (M7).
- [ ] Pair pressed in the first 0.5 s, then failing, can leave a later new `Credentials$` saved but not connected.
- [ ] Control characters in Apple TV text pass through to SIMPL (M8).
- [ ] Full list with reasons: `docs/superpowers/notes/2026-12-13-simplplus-decisions.md`.

## Housekeeping

- [ ] Change the RMC4 `admin` password (it was pasted in chat on Dec 11).
- [ ] Program slot 1 holds the test program; reload "S4260 - Plexus - Lunch Room V1.0" if you want it back.
- [ ] Reopen the Claude app normally (not as administrator) when SIMPL work is done.
- [ ] Optional: a `debugger` account on the RMC4 for the SIMPL debugger tool instead of `admin`.
