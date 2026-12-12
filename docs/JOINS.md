# Apple TV IP: signal list

Every parameter and signal of the SIMPL+ module `AppleTV-IP.usp` (symbol **Apple TV IP**, version 1.0.0). Setup and pairing steps are in [SETUP.md](SETUP.md).

Conventions:

- A digital input acts on the **rising edge**, except the inputs marked *held*, which press on the rising edge and release on the falling edge (they behave like holding a key on the Apple TV remote).
- Arrow inputs are `Nav_Up`, `Nav_Down`, `Nav_Left` and `Nav_Right`, because SIMPL+ reserves `Left` and `Right`.
- Analog outputs are clamped to 0-65535.
- Text reaches SIMPL as 8-bit strings of at most 255 characters. The module maps "…" to "...", curly quotes to straight quotes, en and em dashes to "-", and any other character outside Latin-1 to "?". Latin-1 characters such as é and ü pass unchanged.
- Strings are blank when unknown.
- A string output longer than 255 characters is cut to 252 characters plus "...". The credential outputs are never cut.
- `Now_Playing` off means every `NP_` output stays blank, 0 or low, and the `NP_` inputs do nothing.

## Parameters

| Parameter | Type | Meaning |
| --- | --- | --- |
| `IP_Address` | string (64) | The Apple TV's address. Blank: find the Apple TV by `Device_Name` over mDNS. Recommended, with a DHCP reservation. |
| `Device_Name` | string (64) | The name shown in Settings > General > About > Name (capitals don't matter). Used when `IP_Address` is blank. With an IP address the module reports the name it finds on `Device_Name_Out$`. With both `IP_Address` and `Device_Name` blank, the module takes the first Apple TV it finds, and its files are stored under the key `default` (see SETUP.md); fine for a network with one Apple TV, not otherwise. |
| `Now_Playing` | Off / On (default Off) | On: pairing has two steps (remote, then AirPlay) and the module reads and controls what is playing over AirPlay 2. |
| `Debug` | Off / On (default Off) | On: the module logs what it is doing to the processor console. |

## Setup

| Signal | Dir | Type | Meaning |
| --- | --- | --- | --- |
| `Pair` | in | digital | Start pairing. The Apple TV shows a PIN. |
| `Unpair` | in | digital | Forget the saved pairing (remote and AirPlay). |
| `PIN$` | in | string (8) | The PIN shown on the Apple TV (4 digits). Send it when `PIN_Needed` is high. |
| `Credentials$` | in | string (600) | Paste a pairing in: the compact form (`atv1:...`) or pyatv's `hex:hex:hex:hex` form. |
| `AirPlay_Credentials$` | in | string (600) | The same, for the AirPlay (Now Playing) pairing. Ignored with `Now_Playing` off. |
| `Connected` | out | digital | High when the remote connection is ready and the keys work. |
| `Status$` | out | string | Status text; see the table below. |
| `Status_Code` | out | analog | 0 OK, 1 Compromised, 2 Fault, 3 Not present, 4 Missing, 5 Initializing. |
| `PIN_Needed` | out | digital | High while the Apple TV is showing a PIN and waiting for `PIN$`. |
| `Credentials_Out$` | out | string | The current pairing, in the compact form: `atv1:` followed by base64 fields, about 190 characters. Blank when unpaired. |
| `AirPlay_Credentials_Out$` | out | string | The current AirPlay pairing, in the same compact form. Blank when not paired for Now Playing. |
| `Device_Name_Out$` | out | string | The Apple TV's name. |

The compact form exists because a pairing in pyatv's form (about 275 characters) does not fit a SIMPL+ string output (255). The two credential inputs accept either form. The files saved on the processor stay in pyatv's form.

The credential strings hold the pairing's secret key. Don't show them on a panel, and don't log them.

A constant wired to `Credentials$` or `AirPlay_Credentials$` is applied again at every program load, so it replaces a newer pairing made with `Pair`. Wire one only if you mean it.

### Status texts

| `Status$` | `Status_Code` | Meaning |
| --- | --- | --- |
| Starting... | 5 | The module has started; it connects shortly after. |
| Discovering... | 5 | Finding the Apple TV on the network. |
| Connecting... | 5 | Connecting to the Apple TV (usually within a few seconds). |
| Connected | 0 | Ready; the remote keys work. |
| Not paired | 1 | Press `Pair`. |
| Pair required | 1 | The Apple TV no longer accepts the saved pairing. Press `Pair`. |
| Credentials invalid | 1 | `Credentials$` does not hold a valid pairing. |
| Pairing... starting | 5 | Pairing has begun. |
| Pairing... enter the PIN shown on the TV | 5 | One-step pairing: send the PIN to `PIN$`. |
| Pairing... enter PIN 1 of 2 shown on the TV | 5 | Two-step pairing (`Now_Playing` on): the PIN pairs the remote. |
| Pairing... working (about 5 s) | 5 | The PIN was accepted. |
| Pairing... starting step 2 of 2 | 5 | Step 1 is done; step 2 (AirPlay) is starting. |
| Pairing... enter PIN 2 of 2 shown on the TV | 5 | Send the second PIN to `PIN$`. |
| Pairing... working, step 2 of 2 (about 5 s) | 5 | The second PIN was accepted. |
| Wrong PIN | 2 | Press `Pair` and try again. |
| Pairing failed: ... | 2 | Pairing stopped, with the reason (for example "timed out"). |
| Pairing interrupted; press Pair to try again | 2 | The connection dropped during pairing. |
| Connection lost, retrying in Ns | 2 | The module reconnects by itself: after 2, 4 and 8 s, then every 30 s. |
| Apple TV not found | 3 | Check `Device_Name` or `IP_Address`, and that the Apple TV is on and on the same network. The module keeps looking, every 15 s. |

## Remote

| Signal | Dir | Type | Meaning |
| --- | --- | --- | --- |
| `Nav_Up`, `Nav_Down`, `Nav_Left`, `Nav_Right` | in | digital, *held* | D-pad. |
| `Select` | in | digital, *held* | Select (the centre button). |
| `Menu` | in | digital, *held* | Menu / Back. |
| `Home` | in | digital, *held* | Home (TV). |
| `Play_Pause` | in | digital, *held* | Play/Pause key. |
| `Volume_Up`, `Volume_Down` | in | digital, *held* | Volume. Works only when the Apple TV controls the TV's or receiver's volume (Settings > Remotes and Devices > Volume Control); `Avail_Volume` shows whether it does. |
| `Rewind`, `Fast_Forward` | in | digital, *held* | Rewind and fast-forward; hold to keep going. |
| `Previous`, `Next` | in | digital | Previous and next item. |
| `Skip_Back`, `Skip_Forward` | in | digital | Skip 10 seconds back or forward. |
| `Avail_Play`, `Avail_Pause`, `Avail_Next`, `Avail_Previous`, `Avail_Fast_Forward`, `Avail_Rewind`, `Avail_Volume`, `Avail_Skip_Forward`, `Avail_Skip_Back` | out | digital | Which controls the playing app allows right now. |

## Keyboard

| Signal | Dir | Type | Meaning |
| --- | --- | --- | --- |
| `Keyboard_Set$` | in | string (255) | Replace the text of the field open on the Apple TV. |
| `Keyboard_Append$` | in | string (64) | Add characters to the field (for a panel's on-screen keys). |
| `Keyboard_Backspace` | in | digital | Delete the last character. |
| `Keyboard_Clear` | in | digital | Clear the field. |
| `Keyboard_Active` | out | digital | High while the Apple TV is waiting for text. With no text field open, the keyboard inputs do nothing. |
| `Keyboard_Text$` | out | string | What is in the field. |

## Apps

There are 50 app slots.

| Signal | Dir | Type | Meaning |
| --- | --- | --- | --- |
| `App_Launch[1..50]` | in | digital | Open the app in that slot. |
| `App_Slot$[1..50]` | in | string (128) | Assign an app to a slot, by app name or bundle ID (for example `com.apple.TVWatchList`). `-` keeps the slot empty. Blank text is ignored. |
| `Refresh_Apps` | in | digital | Read the installed apps again (after installing or removing apps). |
| `App_Name$[1..50]` | out | string | The app each slot holds (blank for an empty slot). Use it to label panel buttons. |
| `Installed_App$[1..50]` | out | string | The installed apps in pre-fill order, so a panel can offer a picker. Capped at 50. |
| `App_Count` | out | analog | The number of apps installed on the Apple TV (not capped at 50). |

Slots nobody has set are pre-filled from the installed apps: TV, YouTube, Netflix, Plex, Disney+, Prime Video, HBO Max, Hulu, Paramount+, Peacock, Music and Spotify first (where installed), then the rest in the Apple TV's order.

`App_Slot$` rules:

- Values that arrive in the first 5 seconds after the module starts are ignored, so the choices saved on the processor win. A constant wired to `App_Slot$` therefore doesn't overwrite a saved choice at every program load.
- Values that arrive later are applied and saved.
- A bundle ID (it contains a `.` and no spaces) can be set before the app list has arrived. A name needs the list.

## Now Playing

Only active with `Now_Playing` on. The `NP_` transport inputs are sent over AirPlay; the Remote inputs above are sent over the remote connection.

| Signal | Dir | Type | Meaning |
| --- | --- | --- | --- |
| `NP_Play_Pause` | in | digital | Play or pause. |
| `NP_Previous`, `NP_Next` | in | digital | Previous and next item. |
| `NP_Repeat` | in | digital | Cycle repeat: off, then all, then one, then off again. `NP_Repeat_State` reads 0, 2, 1, 0. |
| `NP_Shuffle` | in | digital | Toggle shuffle. |
| `NP_Seek` | in | analog | Seek to this many seconds. Works where the app allows seeking. |
| `NP_Seek_Progress` | in | analog | Seek to this point on a 0-65535 scale (same scale as `NP_Progress`, so a panel slider can drive it directly). |
| `NP_Connected` | out | digital | High when the AirPlay connection is ready. |
| `NP_Status$` | out | string | Now Playing connection status; see below. |
| `NP_App$` | out | string | The app playing. |
| `NP_Title$`, `NP_Artist$`, `NP_Album$`, `NP_Genre$` | out | string | What is playing. `NP_Artist$` shows the series name when there is no artist. Apps that share little (Netflix sends only a play state) leave some blank. |
| `NP_State$` | out | string | Playing, Paused, Stopped, Loading, Seeking, or Idle (an app is open, nothing is playing). Blank when nothing is known. |
| `NP_Playing` | out | digital | High while playing. |
| `NP_Position`, `NP_Duration` | out | analog | Seconds. Clamped to 65535. |
| `NP_Position_Text$`, `NP_Duration_Text$` | out | string | m:ss, or h:mm:ss from an hour. |
| `NP_Progress` | out | analog | 0-65535 over the duration (for a gauge). |
| `NP_Repeat_State` | out | analog | 0 off, 1 one, 2 all. |
| `NP_Shuffle_On` | out | digital | High while shuffle is on (shuffling albums or songs). |

Other texts may appear: the module shows an error's own text when pairing or connecting fails (for example "Apple TV refused pairing (error N)" or "SRP failed"). Failures while pairing show with code 2; a failure while checking the saved pairing at connect shows with code 1. Treat an unlisted text with code 1 or 2 as a failure and read it for the reason.

### `NP_Status$` texts

| Text | Meaning |
| --- | --- |
| Pair to enable Now Playing | No AirPlay pairing yet. Press `Pair`. |
| Waiting for the remote connection | AirPlay is paired; it connects once the remote connection is up. |
| Waiting for the Apple TV | The Apple TV has not been found yet. |
| Connecting... | Connecting AirPlay. |
| Connected | Ready. |
| Pair required | The AirPlay pairing was removed on the Apple TV. Press `Pair`. |
| Lost, retrying in Ns | AirPlay dropped; it retries after 2, 4 and 8 s, then every 30 s. The remote keeps working. |
| AirPlay credentials invalid | `AirPlay_Credentials$` does not hold a valid pairing. |
| Pairing failed: ... | Step 2 of pairing failed. The text stays until AirPlay next connects, or until `Pair`, `Unpair` or new credentials. |
