# Phase 0–1: Crypto, Codecs and the RMC4 Spike — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A tested `AppleTvIp.Core` library holding every crypto primitive and codec the Apple TV protocols need, checked against the same pyatv-generated data as the Q-SYS plugin, plus a throwaway RMC4 program that proves Core and BouncyCastle run on a 4-Series processor.

**Architecture:** Core is a `netstandard2.0` class library with no Crestron references, so the same assembly runs on the RMC4 (.NET Framework 4.7.2 / Mono) and in xUnit tests on .NET 8. BouncyCastle supplies ChaCha20-Poly1305, X25519 and Ed25519; HKDF uses .NET's own HMAC-SHA512; SRP is our own on `System.Numerics.BigInteger`. Each C# class ports one Lua module from the Q-SYS repo and its tests port that module's Lua tests.

**Tech Stack:** C# (`LangVersion` 12), .NET SDK 8/10, `BouncyCastle.Cryptography` 2.7.0, xUnit, Crestron `Crestron.SimplSharp.SDK.Program` 2.22.59 (spike only), WSL Ubuntu Lua 5.3 (vector export only).

**Spec:** `docs/superpowers/specs/2026-12-11-crestron-port-design.md`

**Source being ported:** the Q-SYS repo at `C:\Claude\Q-SYS-Apple-TV-IP` (tag `v1.3.0`). Every "port" below means: same behaviour, constants and error cases as the named Lua file; read its header comment and tests first.

## Global Constraints

- Core targets `netstandard2.0` only and references no Crestron assembly.
- No C# features that need runtime support missing on .NET Framework 4.7.2: no records, no `init` accessors, no default interface methods. `ValueTuple` is fine.
- `System.Numerics.BigInteger` on netstandard2.0 has no `(isUnsigned, isBigEndian)` constructor or `ToByteArray` overload: convert big-endian unsigned bytes by reversing and appending a `0x00` sign byte, and back by stripping the sign byte and reversing.
- Decoders of data from the network throw `FormatException` on bad input (carrying the Lua module's error text where it has one), never `IndexOutOfRangeException`, `ArgumentException` or a hang.
- Lua tests that only exist for the Q-SYS execution cap (`*_task`, `t.capped`, "fits the Core's execution cap", cost functions) are not ported.
- Line endings: LF for everything except `*.sln` (CRLF).
- MIT licence, copyright (c) 2026 YZ, SmartSpaces.
- Commit after every task; message style as in the Q-SYS repo (`feat(crypto): …`, `test: …`, `chore: …`), ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Push to both remotes (`github`, `forgejo`) at the end of each task.

## Review Focus

1. **Truncated or garbage network input** into TLV8, OPACK, frame, bplist and protobuf decoders: every prefix of a valid vector must throw `FormatException` (or, for the frame reader, yield nothing), never another exception type. Added as a "every truncation throws FormatException" test in Tasks 6–9.
2. **High-bit and leading-zero big integers** in SRP (B or S whose top byte is ≥ 0x80 or 0x00): a sign-byte or padding slip passes most vectors and fails one pairing in 256. Task 5 adds a test that `ToUnsigned(FromUnsigned(x)) == x` for values with top byte 0x00, 0x7F, 0x80 and 0xFF, besides the srptools transcripts that include leading-zero S and A.
3. **Non-ASCII text** (app names, song titles, typed text): strings must round-trip as UTF-8 through OPACK and protobuf and as UTF-16BE through bplist. Tasks 7–9 each add a round-trip test with `"Beyoncé – Café ✓"`.
4. **64-bit integer edges:** OPACK negative integers (8-byte two's complement), protobuf negative varints (10 bytes) and data stream sequence numbers above 2^63 must survive. Covered by the ported Lua tests plus the vector loader test in Task 2 asserting `seqno` `0xAE5FA15BDB55C7AE` loads as that `ulong`.
5. **Core failing to load on the RMC4** (netstandard2.0 facade or BouncyCastle under Crestron's Mono): passes every PC test and fails on hardware. Task 10 is the check.

---

### Task 1: Repository scaffold

**Files:**
- Create: `.gitattributes`, `.gitignore`, `LICENSE` (copy of the Q-SYS repo's, unchanged), `NOTICE.md`, `README.md` (stub: name "Apple TV to Crestron IP Plugin", one-paragraph purpose, "in development", link to the design), `Directory.Build.props`, `AppleTvIp.sln`
- Create: `src/AppleTvIp.Core/AppleTvIp.Core.csproj`, `src/AppleTvIp.Core/Util/Hex.cs`
- Create: `tests/AppleTvIp.Core.Tests/AppleTvIp.Core.Tests.csproj`, `tests/AppleTvIp.Core.Tests/HexTests.cs`

**Interfaces:**
- Produces: namespace `AppleTvIp.Core` (sub-namespaces `.Util`, `.Crypto`, `.Codec`); `public static class Hex { public static byte[] Decode(string hex); public static string Encode(byte[] data); }` (lowercase output; `Decode` throws `FormatException` on odd length or non-hex).

- [ ] **Step 1:** Write `.gitattributes` (`* text=auto eol=lf`, `*.sln text eol=crlf`, `*.png binary`), `.gitignore` (`bin/`, `obj/`, `*.user`, `.vs/`, `__pycache__/`, `*.pyc`), `NOTICE.md` (BouncyCastle MIT; pyatv and srptools MIT, used as references and to generate test data; test data copied from the Q-SYS repo).
- [ ] **Step 2:** `Directory.Build.props`: `LangVersion` 12, `Nullable` disable, `TreatWarningsAsErrors` true, `Deterministic` true. Core csproj: `netstandard2.0`, `PackageReference BouncyCastle.Cryptography 2.7.0`, `RootNamespace AppleTvIp.Core`. Test csproj: `net8.0`, xUnit + `Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio` (current stable), project reference to Core. Add both to `AppleTvIp.sln`.
- [ ] **Step 3: Write the failing test** `HexTests`: `Decode("00ff10")` equals `{0x00,0xFF,0x10}`; `Encode` of that is `"00ff10"`; `Decode("ABcd")` equals `{0xAB,0xCD}`; `Decode("abc")` and `Decode("zz")` throw `FormatException`; `Decode("")` is empty.
- [ ] **Step 4:** Run `dotnet test` from the repo root. Expected: build error, `Hex` not defined.
- [ ] **Step 5:** Implement `Hex`.
- [ ] **Step 6:** Run `dotnet test`. Expected: all pass, 0 warnings.
- [ ] **Step 7:** Commit (`chore: solution, Core and test projects`), push to both remotes.

### Task 2: Test vectors exported to JSON

**Files:**
- Create: `tools/export_vectors.lua`
- Create (generated): `tests/vectors/{aead,hkdf,ed25519,srp,tlv8,opack,bplist,protobuf,mdns,datastream,mrp_capture}.json`
- Create: `tests/AppleTvIp.Core.Tests/Vectors.cs`, `tests/AppleTvIp.Core.Tests/VectorsTests.cs`
- Modify: test csproj (copy `../../tests/vectors/*.json` to the output directory under `vectors/`)

**Interfaces:**
- Produces: `static class Vectors { public static JsonElement[] Load(string name); public static byte[] Bytes(JsonElement e, string property); }` in the test project (`System.Text.Json`). `Load("opack")` reads `vectors/opack.json` (a JSON array) from the test output directory; `Bytes` hex-decodes a string property. Task 7 adds `public static object OpackValue(JsonElement tagged)`, turning the tagged form below into the OPACK value model.

**Export rules** (`tools/export_vectors.lua`, run under WSL from the Q-SYS repo root so `require` finds `src/`):

```
wsl -e sh -c "cd /mnt/c/Claude/Q-SYS-Apple-TV-IP && lua5.3 /mnt/c/Claude/Crestron-Apple-TV-IP/tools/export_vectors.lua /mnt/c/Claude/Crestron-Apple-TV-IP/tests/vectors"
```

- Each `tests/vectors/<name>.lua` becomes `<name>.json`, one JSON object per vector, same keys. `bigint` and `fe25519` are not exported (their code is not ported).
- A key ending in `_lua` loses the suffix and its Lua value is converted: `value_lua` is called as `value_lua(opack, B, D, U)` exactly as `tests/test_opack.lua` does, and the result written in tagged form; other `_lua` values (`items_lua`, `msgs_lua`, `text_lua`, `services_lua`) are written as plain JSON.
- Tagged form: `{"null":true}`, `{"bool":b}`, `{"int":"<decimal int64>"}`, `{"sized":"<decimal>","size":n}`, `{"float":x}`, `{"str":"…"}`, `{"bytes":"<hex>"}`, `{"uuid":"<hex>"}`, `{"array":[…]}`, `{"dict":[[k,v],…]}` (keys tagged too, order kept).
- Integers outside ±2^53 anywhere else (e.g. `seqno`) are written as `"0x…"` hex strings of the unsigned 64-bit value; strings are valid UTF-8 JSON; `nil` fields are omitted.
- Regenerating vectors stays a Q-SYS-repo job (`tools/gen_vectors.py`, `tools/gen_mrp_capture.py`); this script is re-run afterwards.

- [ ] **Step 1: Write the failing test** `VectorsTests`: every name in the list above loads to a non-empty array; `Load("opack")[0]` has `packed == "e4425f69455f68696443425f740a425f78307b425f63e2455f6842745309a10e"`; `Load("opack")[0].value` is a JSON object with a `dict` array whose first pair is `[{"str":"_i"},{"str":"_hidC"}]`; the datastream vector with `kind == "sync2"` has `seqno` parsing (hex) to `0xAE5FA15BDB55C7AEUL`.
- [ ] **Step 2:** Run `dotnet test --filter VectorsTests`. Expected: FAIL (no JSON files).
- [ ] **Step 3:** Write `tools/export_vectors.lua` to the rules above (a small JSON writer with string escaping is part of it) and run it.
- [ ] **Step 4:** Run `dotnet test --filter VectorsTests`. Expected: PASS.
- [ ] **Step 5:** Commit (`test: pyatv vectors exported to JSON`), push.

### Task 3: HKDF and ChaCha20-Poly1305

**Files:**
- Create: `src/AppleTvIp.Core/Crypto/Hkdf.cs`, `src/AppleTvIp.Core/Crypto/Aead.cs`
- Test: `tests/AppleTvIp.Core.Tests/Crypto/HkdfTests.cs`, `tests/AppleTvIp.Core.Tests/Crypto/AeadTests.cs`

**Interfaces:**
- Produces:
  - `public static class Hkdf { public static byte[] Derive(byte[] ikm, byte[] salt, byte[] info, int length); public static byte[] Key(byte[] salt, byte[] info, byte[] secret); }` — HMAC-SHA512; `Key` is pyatv's `hkdf_expand` (32 bytes); `Derive` throws `ArgumentOutOfRangeException` for `length > 255 * 64`.
  - `public static class Aead { public static byte[] Seal(byte[] key, byte[] nonce12, byte[] plaintext, byte[] aad); public static byte[] Open(byte[] key, byte[] nonce12, byte[] sealed, byte[] aad); public static byte[] LabelNonce(string label); public static byte[] CounterNonce(ulong n); public static byte[] HapNonce(ulong n); }` — `Seal` returns ciphertext followed by the 16-byte tag; `Open` returns `null` on a bad tag or input shorter than 16 bytes; `aad == null` means empty. Nonce layouts exactly as in `src/crypto/aead.lua`.

- [ ] **Step 1: Write the failing tests** — port `tests/test_hkdf.lua` and `tests/test_aead.lua` case for case (RFC 8439 §2.8.2 literals, every `hkdf.json`/`aead.json` vector, the tamper cases, nil-AAD, multi-chunk), skipping the execution-cap case. Add `HapNonce(1)` equals `00000000` `0100000000000000`.
- [ ] **Step 2:** Run `dotnet test --filter "HkdfTests|AeadTests"`. Expected: build failure.
- [ ] **Step 3:** Implement `Hkdf` with `System.Security.Cryptography.HMACSHA512` (RFC 5869 extract-then-expand), `Aead` with BouncyCastle `Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305` (`AeadParameters`, 128-bit MAC); catch BouncyCastle's `InvalidCipherTextException` in `Open` and return `null`.
- [ ] **Step 4:** Run the same filter. Expected: PASS.
- [ ] **Step 5:** Commit (`feat(crypto): HKDF-SHA512 and ChaCha20-Poly1305`), push.

### Task 4: X25519 and Ed25519

**Files:**
- Create: `src/AppleTvIp.Core/Crypto/X25519.cs`, `src/AppleTvIp.Core/Crypto/Ed25519.cs`
- Test: `tests/AppleTvIp.Core.Tests/Crypto/X25519Tests.cs`, `tests/AppleTvIp.Core.Tests/Crypto/Ed25519Tests.cs`

**Interfaces:**
- Produces:
  - `public static class X25519 { public static byte[] PublicKey(byte[] privateKey32); public static byte[] SharedSecret(byte[] privateKey32, byte[] peerPublicKey32); }`
  - `public static class Ed25519 { public static byte[] PublicKey(byte[] seed32); public static byte[] Sign(byte[] seed32, byte[] message); public static bool Verify(byte[] publicKey32, byte[] message, byte[] signature); }` — `Verify` returns `false` (never throws) for a signature that is not 64 bytes or a public key that is not 32.

- [ ] **Step 1: Write the failing tests** — port `tests/test_x25519.lua` (RFC 7748 §5.2 vectors 1–2, the 1-iteration and the 1,000-iteration cases, both always run since BouncyCastle is fast; §6.1 public keys and shared secret both sides) and `tests/test_ed25519.lua` (RFC 8032 §7.1 tests 1–3 key/sign/verify, every `ed25519.json` vector, all reject cases including non-canonical S + L and the 63-byte signature), skipping execution-cap cases.
- [ ] **Step 2:** Run `dotnet test --filter "X25519Tests|Ed25519Tests"`. Expected: build failure.
- [ ] **Step 3:** Implement with BouncyCastle `Org.BouncyCastle.Math.EC.Rfc7748.X25519` (`ScalarMultBase`, `ScalarMult`) and `Org.BouncyCastle.Math.EC.Rfc8032.Ed25519` (`GeneratePublicKey`, `Sign`, `Verify`).
- [ ] **Step 4:** Run the same filter. Expected: PASS, including "rejects non-canonical S". If BouncyCastle accepts S + L, add the S < L check in `Verify` before calling it.
- [ ] **Step 5:** Commit (`feat(crypto): X25519 and Ed25519 on BouncyCastle`), push.

### Task 5: SRP-6a client (HAP / srptools-compatible)

**Files:**
- Create: `src/AppleTvIp.Core/Crypto/SrpClient.cs`, `src/AppleTvIp.Core/Crypto/BigEndian.cs`
- Test: `tests/AppleTvIp.Core.Tests/Crypto/SrpClientTests.cs`, `tests/AppleTvIp.Core.Tests/Crypto/BigEndianTests.cs`

**Interfaces:**
- Produces:
  - `internal static class BigEndian { public static BigInteger FromUnsigned(byte[] bigEndian); public static byte[] ToUnsigned(BigInteger value); public static byte[] ToUnsigned(BigInteger value, int width); }` — `ToUnsigned` without width gives minimal bytes (no leading zeros; zero gives one `0x00` byte, as srptools does for 0); with width left-pads. Make Core's internals visible to the test project (`InternalsVisibleTo`).
  - `public sealed class SrpClient { public static readonly byte[] N; public SrpClient(string username, string password, byte[] a32); public byte[] PublicKey(); public byte[] Process(byte[] serverPublicB, byte[] salt); public byte[] SessionKey { get; } public bool VerifyServer(byte[] m2); }` — group, generator 5, SHA-512 and every hash input exactly as the header comment of `src/crypto/srp.lua` (minimal bytes everywhere except k and u, which pad to 384 bytes). `Process` returns M1 (64 bytes) or `null` for B ≡ 0 mod N or B ≥ N, and sets `SessionKey`; `VerifyServer` is `false` before `Process`.

- [ ] **Step 1: Write the failing tests** — port `tests/test_srp.lua` (every `srp.json` transcript: A, M1, K, M2 verify; modified M2; before-process; wrong PIN; B = 0 and B ≥ N), skipping the execution-cap case. `BigEndianTests`: round-trip of `00 01`, `7f ff`, `80 00`, `ff ff` and a 384-byte value with top byte `0x80` (minimal form drops only leading zeros); `ToUnsigned(BigInteger.Zero)` is `{0x00}`; `ToUnsigned(x, 384)` has length 384.
- [ ] **Step 2:** Run `dotnet test --filter "SrpClientTests|BigEndianTests"`. Expected: build failure.
- [ ] **Step 3:** Implement on `System.Numerics.BigInteger` (`BigInteger.ModPow`), SHA-512 from `System.Security.Cryptography`, N copied from `N_HEX` in `src/crypto/srp.lua`.
- [ ] **Step 4:** Run the same filter. Expected: PASS. Also record the time of one `new SrpClient` + `Process` in the test output (`ITestOutputHelper`) for comparison with the RMC4 in Task 10.
- [ ] **Step 5:** Commit (`feat(crypto): SRP-6a client compatible with srptools`), push.

### Task 6: TLV8 and Companion frames

**Files:**
- Create: `src/AppleTvIp.Core/Codec/Tlv8.cs`, `src/AppleTvIp.Core/Codec/Frame.cs`
- Test: `tests/AppleTvIp.Core.Tests/Codec/Tlv8Tests.cs`, `tests/AppleTvIp.Core.Tests/Codec/FrameTests.cs`

**Interfaces:**
- Produces:
  - `public static class Tlv8 { public static byte[] Encode(IEnumerable<KeyValuePair<byte, byte[]>> items); public static Dictionary<byte, byte[]> Decode(byte[] data); }` and `public static class Tlv8Type` with `const byte` fields named and valued as `M.T` in `src/codec/tlv8.lua` (`Method = 0x00, Identifier = 0x01, Salt = 0x02, PublicKey = 0x03, Proof = 0x04, EncryptedData = 0x05, State = 0x06, Error = 0x07, Backoff = 0x08, Signature = 0x0A, Name = 0x11, Flags = 0x13`). Encode splits values over 255 bytes; Decode joins repeated types.
  - `public static class FrameType` (`Noop = 1, PsStart = 3, PsNext = 4, PvStart = 5, PvNext = 6, UOpack = 7, EOpack = 8, POpack = 9`); `public static class Frame { public static byte[] Header(byte frameType, int length); }` (throws `ArgumentOutOfRangeException` over `0xFFFFFF`); `public sealed class FrameReader { public void Push(byte[] data); public bool TryNext(out byte frameType, out byte[] header, out byte[] payload); public int Buffered { get; } }`.

- [ ] **Step 1: Write the failing tests** — port `tests/test_tlv8.lua` and `tests/test_frame.lua` case for case (every `tlv8.json` vector both ways; split at every offset; one byte at a time). Add "every truncation throws FormatException": for each `tlv8.json` vector with a non-empty encoding, every proper prefix that ends inside an item throws `FormatException`.
- [ ] **Step 2:** Run `dotnet test --filter "Tlv8Tests|FrameTests"`. Expected: build failure.
- [ ] **Step 3:** Implement. `FrameReader` must not copy the whole buffer per frame (use an offset into a growing buffer, compacted when consumed).
- [ ] **Step 4:** Run the same filter. Expected: PASS.
- [ ] **Step 5:** Commit (`feat(codec): TLV8 and Companion frames`), push.

### Task 7: OPACK

**Files:**
- Create: `src/AppleTvIp.Core/Codec/Opack.cs`, `src/AppleTvIp.Core/Codec/OpackTypes.cs`
- Modify: `tests/AppleTvIp.Core.Tests/Vectors.cs` (all OPACK tags)
- Test: `tests/AppleTvIp.Core.Tests/Codec/OpackTests.cs`

**Interfaces:**
- Produces (value model; integers are always `long`, floats `double`, text `string`, raw bytes `byte[]`):
  - `public sealed class OpackNull { public static readonly OpackNull Value; }`
  - `public sealed class OpackSized { public OpackSized(long value, int size); public long Value { get; } public int Size { get; } }`
  - `public sealed class OpackUuid { public OpackUuid(byte[] bytes16); public byte[] Bytes { get; } }`
  - `public sealed class OpackArray : List<object> { }`
  - `public sealed class OpackDict : IEnumerable<KeyValuePair<object, object>> { public void Add(object key, object value); public object this[object key] { get; set; } public bool ContainsKey(object key); public int Count { get; } }` — insertion order kept; indexer returns `null` for a missing key; `string` and `long` keys compare by value.
  - `public enum OpackKind { Null, Bool, Int, Float, String, Bytes, Uuid, Array, Dict }`
  - `public static class Opack { public static byte[] Encode(object value); public static object Decode(byte[] data, out byte[] rest); public static OpackKind Kind(object value); public static long Int(object value); }` — encoder never writes back-references; decoder resolves them with pyatv's rules and rejects undefined tags, all as `src/codec/opack.lua`. `Encode` also accepts `int`, `bool`, `string`, `byte[]` from callers.

- [ ] **Step 1: Write the failing tests** — port `tests/test_opack.lua` case for case (each `opack.json` vector: encode equals `packed_norefs`; decode `packed`, `rest` empty, re-encode equals `packed_norefs`; `_hidC` fields; key order; unconsumed bytes; kinds; sized round-trip; float32; negative integers; back-references; every reject case). The "plain Lua tables" case does not apply (C# callers always build `OpackDict`/`OpackArray`). Add: every proper prefix of each `opack.json` `packed` throws `FormatException`; `"Beyoncé – Café ✓"` round-trips.
- [ ] **Step 2:** Run `dotnet test --filter OpackTests`. Expected: build failure.
- [ ] **Step 3:** Implement; add `Vectors.OpackValue` covering every tag.
- [ ] **Step 4:** Run `dotnet test`. Expected: all PASS.
- [ ] **Step 5:** Commit (`feat(codec): OPACK`), push.

### Task 8: Binary property lists

**Files:**
- Create: `src/AppleTvIp.Core/Codec/Bplist.cs`, `src/AppleTvIp.Core/Codec/BplistTypes.cs`
- Test: `tests/AppleTvIp.Core.Tests/Codec/BplistTests.cs`

**Interfaces:**
- Produces (value model: `string`, `long`, `double`, `bool`, `byte[]` for data):
  - `public sealed class BplistUid { public BplistUid(long value); public long Value { get; } }`
  - `public sealed class BplistArray : List<object> { }`
  - `public sealed class BplistDict : List<KeyValuePair<string, object>> { public object Get(string key); }` — ordered; `Get` returns `null` if missing. Decoded dictionaries are `BplistDict` too, so decode then encode is byte-identical.
  - `public static class Bplist { public static byte[] Encode(object root); public static object Decode(byte[] data); public static object ArchiveGet(object archive, params string[] path); }` — encoder follows plistlib's writer as `src/codec/bplist.lua` does (byte-identical output; ASCII or UTF-16BE strings).

- [ ] **Step 1: Write the failing tests** — port from `tests/test_bplist.lua` the cases that use only the codec: "plistlib values of every size decode, and re-encode byte-identically" (`misc` vector) and "decode rejects garbage, truncation and bad offsets". Also: decoding each `clear`/`insert`/`archive` vector and re-encoding it is byte-identical, and `ArchiveGet(Decode(insert.packed), "textOperations", "keyboardOutput", "insertionText")` equals the vector's `text`. (The keyboard payload builders and backspace case move to the Phase 2 plan with `companion/keyboard`.) Add: `"Beyoncé – Café ✓"` round-trips; every proper prefix of the `misc` vector throws `FormatException`.
- [ ] **Step 2:** Run `dotnet test --filter BplistTests`. Expected: build failure.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test`. Expected: all PASS.
- [ ] **Step 5:** Commit (`feat(codec): binary property lists`), push.

### Task 9: Protobuf wire format

**Files:**
- Create: `src/AppleTvIp.Core/Codec/Protobuf.cs`
- Test: `tests/AppleTvIp.Core.Tests/Codec/ProtobufTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class ProtoFields : Dictionary<int, List<object>> { }` — decoded raw values per field number, in order: varint → `long`; fixed64, fixed32 and length-delimited → `byte[]`.
  - `public enum ProtoKind { Varint, String, Bytes, Double, Float, Msg }`
  - `public sealed class ProtoItem { public ProtoItem(int field, ProtoKind kind, object value); }` — `Varint` takes `long` or `bool`; `String` a `string` (UTF-8); `Bytes` a `byte[]`; `Msg` a `List<ProtoItem>` or already-encoded `byte[]`.
  - `public static class Protobuf { public static ProtoFields Decode(byte[] data); public static byte[] Encode(IEnumerable<ProtoItem> items); public static byte[] Varint(long value); public static long ReadVarint(byte[] data, int pos, out int next); public static string Str(ProtoFields f, int n); public static long? Int(ProtoFields f, int n); public static bool? Bool(ProtoFields f, int n); public static double? Double(ProtoFields f, int n); public static float? Float(ProtoFields f, int n); public static ProtoFields Msg(ProtoFields f, int n); public static List<object> All(ProtoFields f, int n); }` — helpers return the last value for field `n`, or `null`, as `src/codec/protobuf.lua`.

- [ ] **Step 1: Write the failing tests** — port `tests/test_protobuf.lua` case for case (varint encodings including −1 as 10 bytes; `seek`, `connection_state` and `updates_config` byte-identical to `protobuf.json`; decode of seek, device info and the Music SET_STATE with the 6 KB blob; truncated input), skipping the Core-budget case. Add: `Str` of a field encoded from `"Beyoncé – Café ✓"` returns it unchanged; every proper prefix of the `device_info` vector throws `FormatException`.
- [ ] **Step 2:** Run `dotnet test --filter ProtobufTests`. Expected: build failure.
- [ ] **Step 3:** Implement. Length-delimited values are copied with one `Buffer.BlockCopy` (no per-byte loop).
- [ ] **Step 4:** Run `dotnet test`. Expected: all PASS.
- [ ] **Step 5:** Commit (`feat(codec): protobuf wire format`), push.

### Task 10: RMC4 spike (throwaway; blocked until SSH access)

Needs from the owner: the RMC4's IP address, an SSH user with key-based login from this PC, and the Apple TV's IP address. Until then, do Steps 1–2 only.

**Files:**
- Create: `spike/AppleTvIp.Spike/AppleTvIp.Spike.csproj`, `spike/AppleTvIp.Spike/ControlSystem.cs`, `spike/README.md` (what it checks, how it was run, the results)

**Interfaces:**
- Consumes: `Aead`, `X25519`, `Ed25519`, `SrpClient`, `Hex` from Core (project reference, so the `.cpz` carries `AppleTvIp.Core.dll` and `BouncyCastle.Cryptography.dll`).
- Produces: nothing reused. Its findings go into `spike/README.md` and settle two "left to the builder" items in the design: BouncyCastle packaging, and `System.Net.Sockets` vs Crestron sockets.

- [ ] **Step 1:** SIMPL# Pro program: `net472`, `Crestron.SimplSharp.SDK.Program` 2.22.59, `ControlSystem : CrestronControlSystem`. `InitializeSystem` registers console command `atvspike <apple-tv-ip>` (`CrestronConsole.AddNewConsoleCommand`) and returns at once. The command runs on a worker thread and prints one `PASS`/`FAIL` line per check, with milliseconds:
  1. ChaCha20-Poly1305: RFC 8439 §2.8.2 seal equals the expected bytes.
  2. X25519: RFC 7748 §6.1 shared secret.
  3. Ed25519: RFC 8032 test 1 sign and verify.
  4. SRP: first `srp.json` transcript's M1 (literal in the code); report the time.
  5. TCP with `System.Net.Sockets.TcpClient`: connect to `<apple-tv-ip>:49153` (Companion's usual port; also try the port from step 6 if found) and report connected/refused.
  6. mDNS with `System.Net.Sockets.UdpClient` from an ephemeral port: send the `query` packet from `mdns.json` to `224.0.0.251:5353` with the QU bit set, wait 3 s, report how many replies arrived and whether one names `_companion-link._tcp`.
  7. Files: write `/user/AppleTV-IP/spike.txt` (path from `Crestron.SimplSharp.CrestronIO.Directory.GetApplicationRootDirectory()`), read it back, report the full path.
  If 5 or 6 fails, repeat it with Crestron's `TCPClient` / `UDPServer` and report both.
- [ ] **Step 2:** Build with `dotnet build -c Release spike/AppleTvIp.Spike`. Expected: a `.cpz` in `bin/Release/net472/`, containing `AppleTvIp.Core.dll` and `BouncyCastle.Cryptography.dll` (list it with `unzip -l`). Commit (`spike: RMC4 check program`), push.
- [ ] **Step 3:** With the owner's SSH access: upload the `.cpz` to the RMC4 by SFTP into a program slot the owner names, load it from the console (`progload`), run `atvspike <apple-tv-ip>`, and save the console output.
- [ ] **Step 4:** Expected: all seven checks PASS. Write `spike/README.md` with the output, the SRP time next to the PC time from Task 5, and the two decisions (packaging; socket classes). If BouncyCastle fails to load, stop and report to the owner: the design's fallback (port the Lua crypto) needs their go-ahead.
- [ ] **Step 5:** Commit (`spike: RMC4 results`), push. Update the design's "Left to the builder" bullets for the two settled items in the same commit.
