using System;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Companion
{
    /// <summary>
    /// Pairing credentials in pyatv's string format, so a pyatv pairing can be
    /// pasted straight into the plugin: hex(ltpk):hex(ltsk):hex(atv_id):hex(client_id).
    /// Ported from companion/credentials.lua.
    /// </summary>
    public sealed class Credentials
    {
        /// <summary>The Apple TV's long-term Ed25519 public key (32 bytes).</summary>
        public byte[] Ltpk;
        /// <summary>Our long-term Ed25519 private seed (32 bytes).</summary>
        public byte[] Ltsk;
        /// <summary>The Apple TV's pairing identifier.</summary>
        public byte[] AtvId;
        /// <summary>Our pairing identifier (a UUID string, as bytes).</summary>
        public byte[] ClientId;

        /// <summary>Parses a pyatv credential string. Surrounding whitespace is ignored.</summary>
        /// <exception cref="FormatException">The text is not four hex fields, or the keys are not 32 bytes.</exception>
        public static Credentials Parse(string text)
        {
            if (text == null) throw new FormatException("credentials missing");
            string[] fields = text.Trim().Split(':');
            if (fields.Length != 4) throw new FormatException("credentials need 4 fields separated by ':'");

            var bin = new byte[4][];
            for (int i = 0; i < 4; i++)
            {
                if (!IsHex(fields[i])) throw new FormatException("credentials field " + (i + 1) + " is not hex");
                bin[i] = Hex.Decode(fields[i]);
            }
            if (bin[0].Length != 32 || bin[1].Length != 32) throw new FormatException("credentials keys must be 32 bytes");

            return new Credentials { Ltpk = bin[0], Ltsk = bin[1], AtvId = bin[2], ClientId = bin[3] };
        }

        /// <summary>Formats as pyatv's credential string (lowercase hex).</summary>
        public string Format() =>
            string.Join(":", new[] { Hex.Encode(Ltpk), Hex.Encode(Ltsk), Hex.Encode(AtvId), Hex.Encode(ClientId) });

        // Lua's unhex rejects empty, odd-length and non-hex fields alike; Hex.Decode throws on
        // odd length with a different message, so the check happens first.
        private static bool IsHex(string field)
        {
            if (field.Length == 0 || field.Length % 2 != 0) return false;
            foreach (char c in field)
            {
                bool digit = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!digit) return false;
            }
            return true;
        }
    }
}
