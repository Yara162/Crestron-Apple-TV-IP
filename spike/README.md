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
