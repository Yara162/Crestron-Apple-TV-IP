using System;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using AppleTvIp.Core.Util;
using BcBigInteger = Org.BouncyCastle.Math.BigInteger;

namespace AppleTvIp.Core.Crypto
{
    /// <summary>Which big-integer library does the modular exponentiation (the rest is shared).</summary>
    internal enum ModPowKind { System, BouncyCastle }

    /// <summary>
    /// SRP-6a client for HomeKit-style pair-setup: RFC 5054 3072-bit group, generator 5, SHA-512.
    /// Byte-for-byte compatible with srptools 1.0.1 as pyatv uses it (ported from src/crypto/srp.lua):
    /// wherever srptools hashes an integer it uses minimal big-endian bytes; only k and u pad to
    /// the 384-byte modulus width.
    /// <code>
    /// k = H(N | PAD(g))              x = H(salt | H(I ":" P))
    /// u = H(PAD(A) | PAD(B))         S = (B - k*g^x)^(a + u*x) mod N
    /// K = H(S)
    /// M1 = H(H(N) xor H(g) | H(I) | salt | A | B | K)   (the first two hashes without leading zeros)
    /// M2 = H(A | M1 | K)
    /// </code>
    /// </summary>
    public sealed class SrpClient
    {
        public static readonly byte[] N = Hex.Decode(
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74" +
            "020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437" +
            "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF05" +
            "98DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB" +
            "9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF695581718" +
            "3995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33" +
            "A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7" +
            "ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864" +
            "D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD946E2" +
            "08E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF");

        private const int Width = 384;
        private static readonly byte[] G = { 5 };
        private static readonly BigInteger NInt = BigEndian.FromUnsigned(N);
        private static readonly BigInteger GInt = new BigInteger(5);

        private static readonly BcBigInteger NBc = new BcBigInteger(1, N);

        private readonly ModPowKind _kind;
        private readonly string _username;
        private readonly string _password;
        private readonly BigInteger _a;
        private readonly BigInteger _A;
        private byte[] _m1;

        public SrpClient(string username, string password, byte[] a32) : this(username, password, a32, ModPowKind.BouncyCastle) { }

        internal SrpClient(string username, string password, byte[] a32, ModPowKind kind)
        {
            _kind = kind;
            _username = username;
            _password = password;
            _a = BigEndian.FromUnsigned(a32);
            _A = ModPow(GInt, _a);
        }

        /// <summary>The 64-byte session key, set by <see cref="Process"/>.</summary>
        public byte[] SessionKey { get; private set; }

        /// <summary>A, minimal big-endian bytes (as pyatv sends it).</summary>
        public byte[] PublicKey() => BigEndian.ToUnsigned(_A);

        /// <summary>M1 (64 bytes), or null for an invalid B (0 mod N, or at least N).</summary>
        public byte[] Process(byte[] serverPublicB, byte[] salt)
        {
            BigInteger b = BigEndian.FromUnsigned(serverPublicB);
            if (b.IsZero || b >= NInt) return null;

            byte[] aMin = PublicKey(), bMin = BigEndian.ToUnsigned(b);
            BigInteger k = BigEndian.FromUnsigned(H(N, Pad(G)));
            BigInteger x = BigEndian.FromUnsigned(H(salt, H(Encoding.UTF8.GetBytes(_username + ":" + _password))));
            BigInteger u = BigEndian.FromUnsigned(H(Pad(aMin), Pad(bMin)));

            BigInteger kv = k * ModPow(GInt, x) % NInt;
            BigInteger baseValue = ((b - kv) % NInt + NInt) % NInt;
            BigInteger s = ModPow(baseValue, _a + u * x);

            SessionKey = H(BigEndian.ToUnsigned(s));
            byte[] hN = H(N), hG = H(G);
            byte[] xorNG = new byte[hN.Length];
            for (int i = 0; i < hN.Length; i++) xorNG[i] = (byte)(hN[i] ^ hG[i]);
            _m1 = H(Strip(xorNG), Strip(H(Encoding.UTF8.GetBytes(_username))), salt, aMin, bMin, SessionKey);
            return _m1;
        }

        /// <summary>True if the Apple TV's proof M2 matches; false before <see cref="Process"/>.</summary>
        public bool VerifyServer(byte[] m2)
        {
            if (_m1 == null || m2 == null) return false;
            byte[] expected = H(PublicKey(), _m1, SessionKey);
            if (m2.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) diff |= expected[i] ^ m2[i];
            return diff == 0;
        }

        // base and exponent are non-negative; the modulus is always N.
        private BigInteger ModPow(BigInteger value, BigInteger exponent)
        {
            if (_kind == ModPowKind.System) return BigInteger.ModPow(value, exponent, NInt);
            var r = new BcBigInteger(1, BigEndian.ToUnsigned(value)).ModPow(new BcBigInteger(1, BigEndian.ToUnsigned(exponent)), NBc);
            return BigEndian.FromUnsigned(r.ToByteArrayUnsigned());
        }

        private static byte[] Pad(byte[] s) => BigEndian.ToUnsigned(BigEndian.FromUnsigned(s), Width);

        private static byte[] Strip(byte[] s)
        {
            int i = 0;
            while (i < s.Length - 1 && s[i] == 0) i++;
            return s.Skip(i).ToArray();
        }

        private static byte[] H(params byte[][] parts)
        {
            using (var sha = SHA512.Create())
            {
                foreach (var p in parts) sha.TransformBlock(p, 0, p.Length, null, 0);
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return sha.Hash;
            }
        }
    }
}
