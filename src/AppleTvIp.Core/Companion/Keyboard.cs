using System;
using AppleTvIp.Core.Codec;

namespace AppleTvIp.Core.Companion
{
    public enum KeyboardOp { Append, Set, Clear, Backspace }

    /// <summary>
    /// Text input on the Apple TV (Apple's "RTI", remote text input), as pyatv 0.18.0 does it over
    /// Companion (ported from src/companion/keyboard.lua). Each operation restarts the text-input
    /// session (_tiStop, then _tiStart), whose reply carries _tiD: an NSKeyedArchiver plist with the
    /// session id and the field's current text. It then sends _tiC events with pyatv's two payloads:
    /// clear, and insert text. No _tiD means no text field is active.
    /// </summary>
    public static class Keyboard
    {
        private static BplistDict D(params (string Key, object Value)[] items)
        {
            var d = new BplistDict();
            foreach (var (k, v) in items) d.Add(new System.Collections.Generic.KeyValuePair<string, object>(k, v));
            return d;
        }

        private static BplistArray A(params object[] items)
        {
            var a = new BplistArray();
            a.AddRange(items);
            return a;
        }

        private static BplistUid U(long v) => new BplistUid(v);

        private static BplistDict Class(string name) =>
            D(("$classname", name), ("$classes", A(name, "NSObject")));

        private static byte[] Archive(params object[] objects) =>
            Bplist.Encode(D(
                ("$version", 100000L),
                ("$archiver", "RTIKeyedArchiver"),
                ("$top", D(("textOperations", U(1)))),
                ("$objects", A(objects))));

        public static byte[] ClearPayload(byte[] sessionUuid) =>
            Archive(
                "$null",
                D(("$class", U(7)), ("targetSessionUUID", U(5)), ("keyboardOutput", U(2)), ("textToAssert", U(4))),
                D(("$class", U(3))),
                Class("TIKeyboardOutput"),
                "",
                D(("NS.uuidbytes", sessionUuid), ("$class", U(6))),
                Class("NSUUID"),
                Class("RTITextOperations"));

        public static byte[] InsertPayload(byte[] sessionUuid, string text) =>
            Archive(
                "$null",
                D(("keyboardOutput", U(2)), ("$class", U(7)), ("targetSessionUUID", U(5))),
                D(("insertionText", U(3)), ("$class", U(4))),
                text,
                Class("TIKeyboardOutput"),
                D(("NS.uuidbytes", sessionUuid), ("$class", U(6))),
                Class("NSUUID"),
                Class("RTITextOperations"));

        /// <summary>The session id and current text of a _tiD archive; false if it is not a text session.</summary>
        public static bool ReadState(byte[] tiD, out byte[] sessionUuid, out string text)
        {
            sessionUuid = null;
            text = "";
            object a;
            try { a = Bplist.Decode(tiD); }
            catch (FormatException) { return false; }
            if (!(Bplist.ArchiveGet(a, "sessionUUID") is byte[] uuid)) return false;
            sessionUuid = uuid;
            text = Bplist.ArchiveGet(a, "documentState", "docSt", "contextBeforeInput") as string ?? "";
            return true;
        }

        /// <summary>Removes the last character, keeping a surrogate pair together.</summary>
        public static string DropLastChar(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int n = text.Length;
            int cut = n >= 2 && char.IsLowSurrogate(text[n - 1]) && char.IsHighSurrogate(text[n - 2]) ? n - 2 : n - 1;
            return text.Substring(0, cut);
        }

        /// <summary>The _tiD bytes of a _tiStart reply (or _tiStarted event), if any.</summary>
        public static byte[] TiDOf(object content) => (content as OpackDict)?["_tiD"] as byte[];

        private static void TiEvent(Session session, byte[] payload)
        {
            var c = new OpackDict();
            c["_tiV"] = 1L;
            c["_tiD"] = payload;
            session.Event("_tiC", c);
        }

        /// <summary>
        /// Runs one text operation; <paramref name="done"/> gets the field's new text, or (null, error)
        /// ("no text field" when none is active).
        /// </summary>
        public static void Run(Session session, KeyboardOp op, string arg, Action<string, string> done)
        {
            session.Request("_tiStop", new OpackDict(), (_, __) =>
            {
                session.Request("_tiStart", new OpackDict(), (msg, err) =>
                {
                    if (msg == null) { done(null, err); return; }
                    byte[] tiD = TiDOf(msg["_c"]);
                    byte[] uuid = null;
                    string current = "";
                    if (tiD == null || !ReadState(tiD, out uuid, out current))
                    {
                        done(null, "no text field");
                        return;
                    }
                    string newText;
                    if (op == KeyboardOp.Append)
                    {
                        newText = current + arg;
                        TiEvent(session, InsertPayload(uuid, arg));
                    }
                    else
                    {
                        if (op == KeyboardOp.Set) newText = arg ?? "";
                        else if (op == KeyboardOp.Clear) newText = "";
                        else newText = DropLastChar(current);
                        TiEvent(session, ClearPayload(uuid));
                        if (newText != "") TiEvent(session, InsertPayload(uuid, newText));
                    }
                    done(newText, null);
                });
            });
        }
    }
}
