# Apple TV IP: setup

Commissioning steps for each Apple TV the module controls. Do these before pairing. Every signal is listed in [JOINS.md](JOINS.md).

## Apple TV settings

| Setting | Value | Why |
| --- | --- | --- |
| Settings > General > Sleep After | **Never** | The module controls the Apple TV over the network. Waking an Apple TV from deep sleep over IP is unreliable, so keeping it awake means the module never has to. |

The module has no Sleep or Wake signal for this reason. If someone puts the Apple TV to sleep with its own remote, wake it with that remote.

## Network

- Put the Apple TV and the processor on the same subnet. With the IP address blank, the module finds the Apple TV with mDNS (Bonjour), which does not cross routers. (Finding it by name has not been tried yet on a processor's Control Subnet; configuring the IP address is unaffected.)
- Give the Apple TV a DHCP reservation, so the address stays the same if you configure the IP address.
- Set the processor's network time (SNTP). Now Playing's position is worked out from the Apple TV's timestamps, so the processor's clock has to be right.

## Adding the module

1. Copy `AppleTV-IP.clz`, `AppleTV-IP.usp` and `AppleTV-IP.ush` into your SIMPL Windows program folder, or into the user SIMPL+ folder. All three must sit together: SIMPL Windows lists the symbol from the `.ush`, and the module needs the `.clz` beside it.
2. In SIMPL Windows, add **Apple TV IP** from the SIMPL+ module list. The symbol currently shows under Miscellaneous; the category will be set after the processor test.
3. Use one module per Apple TV.
4. Set the parameters:
   - **IP_Address** (recommended, with a DHCP reservation): the module connects to the Apple TV at that address and shows the name it reports on `Device_Name_Out$`.
   - **Device_Name**, with `IP_Address` blank: the Apple TV's name as shown in Settings > General > About > Name (for example "Living room Apple TV"; capitals don't matter). The module finds it on the network by that name.
   - **Now_Playing**: Off or On. On adds a second pairing step and the Now Playing signals.
   - **Debug**: Off or On. On writes a log to the processor console.
5. Wire the signals you need (see [JOINS.md](JOINS.md)). SIMPL Windows treats the symbol as incomplete until every input has something on it, so tie off the ones you don't use (right-click the symbol and choose Make Symbol Complete, or wire `0` and `""` by hand). Outputs can be left unconnected. Then compile and load the program.

## Pairing

Pairing is done once per Apple TV and takes about 5 seconds of work after the PIN (the processor does the maths on a background thread; nothing else in the program stalls).

1. Pulse `Pair`. The Apple TV shows a 4-digit PIN, `PIN_Needed` goes high and `Status$` reads "Pairing... enter the PIN shown on the TV".
2. Send the PIN to `PIN$` (as a string, for example from a keypad on the panel). `Status$` reads "Pairing... working (about 5 s)".
3. When pairing finishes, `Status$` reads **Connected** and `Credentials_Out$` fills in. On the Apple TV the module is listed as **Apple TV to Crestron IP Plugin** under Settings > Remotes and Devices.

With **Now_Playing** On, pairing has two steps, each with its own PIN:

1. Pulse `Pair`. `Status$` reads "Pairing... enter PIN 1 of 2 shown on the TV". Send the PIN to `PIN$` (this pairs the remote).
2. `Status$` reads "Pairing... starting step 2 of 2", then, after a few seconds, "Pairing... enter PIN 2 of 2 shown on the TV". Send the new PIN to `PIN$` (this pairs AirPlay, which carries what is playing).
3. `Status$` reads **Connected**; `AirPlay_Credentials_Out$` fills in and `NP_Connected` goes high.

Notes on pairing:

- Pairing steps time out: 15 seconds for each step that the Apple TV answers, 5 minutes for you to type a PIN.
- After a failed or abandoned pairing, if the module has a saved pairing, it reconnects with it 30 seconds later. The error text stays readable until then.
- With Now Playing On, if step 2 fails, step 1's pairing is kept and the remote connects at once. `NP_Status$` then reads "Pairing failed: ..." until AirPlay next connects, or until you pulse `Pair` or `Unpair`, or send new credentials. Pulse `Pair` to redo both steps.
- A wrong PIN 2 means doing both PINs again. This leaves an extra pairing listed on the Apple TV, which you can remove under Settings > Remotes and Devices.
- **Never use the same pairing in two modules, or in two systems.** The Apple TV keeps one session per pairing, so two controllers using one pairing knock each other off every few seconds. The module then backs off (2, 4, 8, then 30 seconds) and, with `Debug` on, logs a hint. Pair each module separately.

### Moving a pairing

`Credentials_Out$` and `AirPlay_Credentials_Out$` carry a compact form, `atv1:` followed by base64 fields (about 190 characters), because a pairing in pyatv's form (about 275 characters) does not fit a SIMPL+ string output (255). `Credentials$` and `AirPlay_Credentials$` accept either form, so a pairing made with pyatv (`atvremote --protocol companion pair`) pastes straight in.

The files saved on the processor stay in pyatv's form. To move a pairing to Q-SYS or pyatv, take it from the file, or paste the compact form back into this module's `Credentials$`.

Treat credentials like passwords: they let anything on the network control the Apple TV. Don't show them on a panel by default. The module never logs them.

A constant wired into `Credentials$` or `AirPlay_Credentials$` is applied again at every program load. It replaces a newer pairing made with `Pair`, so wire one only if you mean it.

## Storage

The module saves its files on the processor, in `/user/AppleTV-IP/`:

| File | Holds |
| --- | --- |
| `<key>.txt` | The remote pairing (pyatv form). |
| `<key>-airplay.txt` | The AirPlay pairing (pyatv form). |
| `<key>-apps.txt` | The app slot choices. |

`<key>` is the IP address if one is set, else the device name, else `default`. With both blank, the module takes the first Apple TV it finds and uses `default`, so use that only where there is one Apple TV. Characters other than A-Z, a-z, 0-9, `_` and `-` become `_` (so `192.168.1.20` is stored as `192_168_1_20`).

After a program load or a reboot, the module reads the pairing back and reconnects without a PIN, usually within a few seconds. **Unpair** forgets the pairing; the Apple TV also lists it under Settings > Remotes and Devices, where it can be removed.

## Apps

- When the module connects it reads the list of apps installed on the Apple TV. `App_Count` shows how many there are; `Installed_App$[1..50]` lists the first 50, in pre-fill order, so a panel can offer a picker.
- Slots nobody has set are pre-filled: TV, YouTube, Netflix, Plex, Disney+, Prime Video, HBO Max, Hulu, Paramount+, Peacock, Music and Spotify first (where installed), then the rest in the Apple TV's order. `App_Name$[n]` shows what each slot holds; `App_Launch[n]` opens it.
- To assign a slot, send an app name or bundle ID to `App_Slot$[n]`. `-` keeps the slot empty (pre-filling leaves it empty). Blank text is ignored.
- Values sent in the first 5 seconds after the module starts are ignored, so the saved choices win and a constant wired to `App_Slot$` doesn't overwrite them at every load. Later values are applied and saved.
- A bundle ID (it contains a `.` and no spaces) can be set before the app list arrives. A name needs the list.
- Choices are saved in `<key>-apps.txt`, so they survive program loads. Pulse `Refresh_Apps` after installing or removing apps.
- The Apple TV's protocol gives names only, no icons.

## Remote and keyboard

- The remote inputs marked *held* in [JOINS.md](JOINS.md) press on the rising edge and release on the falling edge, so holding a panel button works like holding the Apple TV remote key. Use a momentary (not toggling) button.
- Volume works only when the Apple TV controls the TV's or receiver's volume (Settings > Remotes and Devices > Volume Control, over HDMI-CEC or IR); `Avail_Volume` shows whether it does. Over CEC or IR the Apple TV can only step the volume up and down.
- The keyboard types into the text field that is open on the Apple TV (a YouTube search, a sign-in box). Feed `Keyboard_Append$` from a panel's on-screen keys, or send a whole entry to `Keyboard_Set$` to replace the field's text. `Keyboard_Active` goes high while the Apple TV is waiting for text; `Keyboard_Text$` shows what is in the field. With no text field open, the keyboard inputs do nothing.

## Now Playing

- Set **Now_Playing** to On. The module reads what is playing over AirPlay 2, the way an iPhone does, and controls it with the `NP_` inputs. Apps that share little (Netflix sends only a play state) leave some outputs blank.
- Pairing takes two steps (see Pairing). Without the second pairing, `NP_Status$` reads "Pair to enable Now Playing" and the remote still works.
- `NP_Position` is worked out from the Apple TV's timestamps, so the processor needs network time (SNTP). While paused, the position is the last one the Apple TV reported.
- `NP_Position` and `NP_Duration` are in seconds, clamped to 65535. `NP_Progress` and `NP_Seek_Progress` use 0-65535 over the duration, so a panel slider can drive them directly.
- The `NP_` transport inputs (`NP_Play_Pause`, `NP_Previous`, `NP_Next`) go over AirPlay. The Remote inputs go over the remote connection.
- Now Playing has its own status line, `NP_Status$` (see [JOINS.md](JOINS.md)). The remote keeps working when AirPlay is down.
- The sticky text: after a failed step 2, `NP_Status$` reads "Pairing failed: ..." and masks "Connecting..." and "Lost, retrying" until AirPlay is next ready, or until `Pair`, `Unpair` or new credentials.

## Status

| `Status$` | Code | Meaning |
| --- | --- | --- |
| Connected | 0 | Ready; the remote keys work. |
| Starting... / Discovering... / Connecting... | 5 | Finding or connecting to the Apple TV. Connecting usually takes a few seconds. |
| Not paired | 1 | Pulse `Pair`. |
| Pair required | 1 | The Apple TV no longer accepts the saved pairing (unpaired on the TV, or a different Apple TV). Pulse `Pair`. |
| Credentials invalid | 1 | `Credentials$` does not hold a valid pairing. |
| Wrong PIN | 2 | Pulse `Pair` and try again. |
| Pairing failed: ... / Pairing interrupted; press Pair to try again | 2 | Pairing stopped; the text gives the reason. |
| Connection lost, retrying in Ns | 2 | The module reconnects automatically: after 2, 4 and 8 seconds, then every 30 seconds. |
| Pairing... enter the PIN / enter PIN 1 of 2 / enter PIN 2 of 2 | 5 | Send the PIN to `PIN$` (see Pairing). |
| Apple TV not found | 3 | Check `Device_Name` or `IP_Address`, and that the Apple TV is on and on the same network. The module keeps looking. |

Codes: 0 OK, 1 Compromised, 2 Fault, 3 Not present, 4 Missing, 5 Initializing.

Other texts may appear: when pairing or connecting fails the module shows the error's own text (for example "Apple TV refused pairing (error N)", "SRP failed"). Failures while pairing show with code 2; a failure while checking the saved pairing shows with code 1. `NP_Status$` can likewise show the raw reason an AirPlay connection closed.

`NP_Status$` (with Now_Playing On): **Connected**, **Connecting...**, **Waiting for the remote connection**, **Waiting for the Apple TV**, **Pair to enable Now Playing**, **Pair required** (the AirPlay pairing was removed on the Apple TV: pulse `Pair`), **Lost, retrying in Ns** (it reconnects on its own), **AirPlay credentials invalid**, and **Pairing failed: ...**.

## Debug output and logs

- Set **Debug** to On to write a log of what the module is doing to the processor console (every line starts with `AppleTV-IP[<ip or name>]:`). Watch it in Toolbox's console, or over SSH.
- The error log gets one notice when the module starts, with its version, and unexpected errors only, each starting with `AppleTV-IP[<ip or name>]:`. At most five errors an hour are written for each module, then one line saying the rest are suppressed (turn Debug on to see them all). An Apple TV that is off or unplugged does not fill it.
- Credentials are never logged.
- With Debug off, the module is quiet.

## Development

Build the module (needs the .NET SDK and SIMPL Windows):

```
powershell -ExecutionPolicy Bypass -File tools/build_module.ps1
```

It writes `dist/AppleTV-IP.clz`, `dist/AppleTV-IP.usp` and the compiled header `dist/AppleTV-IP.ush`. The library merges Core and BouncyCastle into one assembly with ILRepack and `tools/Internalize`, so SIMPL+ sees only the module's own class. `dotnet build -o` is not supported for the Crestron project; use the script.

Run the tests, on net8.0 and net472:

```
dotnet test AppleTvIp.sln
```

The end-to-end tests run Core against a fake Apple TV built on pyatv's server-side code. Run `tools/setup_e2e.ps1` once, then:

```
dotnet test AppleTvIp.sln --filter Category=E2E
```
