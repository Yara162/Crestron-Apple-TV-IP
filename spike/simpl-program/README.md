# Bare RMC4 test program for the SIMPL+ module

`AppleTV-IP-Module-Test.smw`: an RMC4 program with one `Apple TV IP` symbol (IP `"10.0.5.118"`,
Now_Playing On, Debug On), 35 named `atv_*` test signals, the other inputs tied off, and a Buffer
that only seeds the signal list. Put `dist/AppleTV-IP.clz`, `.usp` and `.ush` beside it, compile in
SIMPL Windows, load, and drive it with `SETSIGNAL` from the console. Results: `spike/README.md`.
