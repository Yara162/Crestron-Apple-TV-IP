using System;
using System.Collections.Generic;
using System.IO;
using AppleTvIp.Core.Crypto;

namespace AppleTvIp.Core.AirPlay
{
    /// <summary>
    /// HAP framing for AirPlay 2 connections after pair-verify (pyatv auth/hap_session.py):
    /// plaintext goes in blocks of at most 1024 bytes, each sent as a 2-byte little-endian length
    /// (also the AAD), then the ChaCha20-Poly1305 ciphertext and tag. Each direction counts its
    /// blocks from 0 (ported from src/airplay/hap.lua).
    /// </summary>
    public sealed class Hap
    {
        public const int BlockSize = 1024;
        private const int Tag = 16;

        private readonly byte[] _outKey;
        private readonly byte[] _inKey;
        private ulong _outN;
        private ulong _inN;
        private byte[] _buf = new byte[0];

        public Hap(byte[] outKey, byte[] inKey)
        {
            _outKey = outKey;
            _inKey = inKey;
        }

        /// <summary>Bytes waiting for the rest of a block.</summary>
        public int Buffered => _buf.Length;

        /// <summary>Outgoing data in blocks of at most 1024 bytes (empty input gives no blocks).</summary>
        public byte[] Seal(byte[] plain)
        {
            var o = new MemoryStream();
            for (int pos = 0; pos < plain.Length; pos += BlockSize)
            {
                int n = Math.Min(BlockSize, plain.Length - pos);
                var block = new byte[n];
                Buffer.BlockCopy(plain, pos, block, 0, n);
                var aad = new[] { (byte)n, (byte)(n >> 8) };
                byte[] sealedBlock = Aead.Seal(_outKey, Aead.HapNonce(_outN), block, aad);
                _outN++;
                o.Write(aad, 0, 2);
                o.Write(sealedBlock, 0, sealedBlock.Length);
            }
            return o.ToArray();
        }

        /// <summary>
        /// Buffers incoming bytes and returns the plaintext of every complete block (empty if none).
        /// Call in arrival order. Throws FormatException if a block fails authentication.
        /// </summary>
        public byte[] Receive(byte[] bytes)
        {
            var all = new byte[_buf.Length + bytes.Length];
            Buffer.BlockCopy(_buf, 0, all, 0, _buf.Length);
            Buffer.BlockCopy(bytes, 0, all, _buf.Length, bytes.Length);

            var o = new MemoryStream();
            int pos = 0;
            while (all.Length - pos >= 2)
            {
                int len = all[pos] | (all[pos + 1] << 8);
                int end = pos + 2 + len + Tag;
                if (end > all.Length) break;
                var aad = new[] { all[pos], all[pos + 1] };
                var sealedBlock = new byte[len + Tag];
                Buffer.BlockCopy(all, pos + 2, sealedBlock, 0, sealedBlock.Length);
                ulong n = _inN++;
                pos = end;
                byte[] plain = Aead.Open(_inKey, Aead.HapNonce(n), sealedBlock, aad);
                if (plain == null)
                {
                    _buf = new byte[0];
                    throw new FormatException("hap: block failed authentication");
                }
                o.Write(plain, 0, plain.Length);
            }
            _buf = new byte[all.Length - pos];
            Buffer.BlockCopy(all, pos, _buf, 0, _buf.Length);
            return o.ToArray();
        }
    }
}
