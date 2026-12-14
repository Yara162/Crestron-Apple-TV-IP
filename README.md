# Apple TV to Crestron IP Plugin

A SIMPL Windows module for Crestron 4-Series processors that controls an Apple TV over the network: PIN pairing from the program, every remote key, keyboard, apps and Now Playing, with no bridge PC or IR. It is a port of the [Q-SYS Apple TV IP plugin](https://github.com/Yara162/Q-SYS-Apple-TV-IP) 1.3.0. On the Apple TV the pairing is listed as **Apple TV to Crestron IP Plugin**; in SIMPL Windows the symbol is **Apple TV IP**.

See the [setup guide](docs/SETUP.md) for commissioning, pairing and the status messages, and the [signal list](docs/JOINS.md) for every input, output and parameter.

## Install

Copy `dist/AppleTV-IP.clz` and `dist/AppleTV-IP.usp` into your SIMPL Windows program folder (or the user SIMPL+ folder); both must sit together. Add **Apple TV IP** to the program, one module per Apple TV, and set the parameters. Steps are in [docs/SETUP.md](docs/SETUP.md).

## Status

Version 1.0.0. It finds an Apple TV by IP address or name, pairs with the PIN shown on the TV and keeps the pairing on the processor, sends the d-pad, Select, Menu, Home, Play/Pause, Previous, Next, skip, rewind/fast-forward and volume keys with available-control feedback, types into the Apple TV's text fields, opens apps from 50 slots pre-filled from the installed apps, and (with `Now_Playing` on) shows and controls what is playing over AirPlay 2 (pairing then asks for a second PIN).

The module is 4-Series only. The SIMPL+ category is not set yet (the symbol shows under Miscellaneous); it will be set after the processor test.

## Tested on

| | |
|---|---|
| Apple TV | Apple TV 4K (A2737, AppleTV14,1), tvOS 27.2.1 |
| Processor | RMC4, firmware 2.8006.00323.01 |

Confirmed on a PC against that Apple TV: discovery by IP address and by name, PIN pairing (one and two steps), reconnecting from the saved pairing, every remote key, keyboard, app launch and Now Playing (Apple TV app; position, seek and play/pause). Confirmed on the RMC4 with the shipped `AppleTV-IP.dll`, driven from a test program: two-step PIN pairing, pairing storage in `/user/AppleTV-IP/`, the remote connection and app list, Now Playing in the TV app and Apple Music (seek, play/pause, next, repeat, shuffle), keyboard, and reconnecting with no PIN after a program restart and after a reboot. Not yet confirmed on hardware: the SIMPL+ module wrapper in a compiled SIMPL Windows program.

RMC4 module test: pending. Not yet checked on the processor: the module loaded from SIMPL Windows, pairing, the remote, Now Playing, the `/user/AppleTV-IP/` storage folder, and surviving program loads and reboots.

Also covered by unit tests and an end-to-end test against a fake Apple TV built on pyatv's server-side code.

## Development

Build the module (needs the .NET SDK and SIMPL Windows):

```
powershell -ExecutionPolicy Bypass -File tools/build_module.ps1
```

It writes `dist/AppleTV-IP.clz` and `dist/AppleTV-IP.usp`. Core and BouncyCastle are merged into the library with ILRepack and `tools/Internalize`, so SIMPL+ sees only the module. `dotnet build -o` is not supported for the Crestron project.

Run the tests (net8.0 and net472):

```
dotnet test AppleTvIp.sln
```

End-to-end tests against the fake Apple TV need `tools/setup_e2e.ps1` once, then `dotnet test AppleTvIp.sln --filter Category=E2E`.

The design is in [docs/superpowers/specs/2026-12-11-crestron-port-design.md](docs/superpowers/specs/2026-12-11-crestron-port-design.md).

## License

MIT, copyright (c) 2026 YZ, SmartSpaces. See [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).
