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
5. TCP connect to the Apple TV's Companion port 49153 with `System.Net.Sockets` (and the port mDNS reports, if different)
6. mDNS query for `_companion-link._tcp` to 224.0.0.251:5353 from an ephemeral port, QU bit set, with `System.Net.Sockets`
7. Write and read back `/user/AppleTV-IP/spike.txt`

## Results

Not run yet: waiting for SSH access to the RMC4 (firmware 2.8006.00323.01).
