using System;
using System.Collections.Generic;
using System.Globalization;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;

namespace AppleTvIp.Core.Controller
{
    // Remote keys, media control, keyboard, app slots and the session's feedback events
    // (ported from the apps, playback, keyboard and controls sections of controller.lua).
    public sealed partial class AppleTvController
    {
        private const double SkipSeconds = 10.0;

        private AppSlots _slots;
        private int _appCount;
        private MediaFlags _flags;
        private bool _keyboardActive;
        private readonly List<KeyValuePair<KeyboardOp, string>> _kbQueue = new List<KeyValuePair<KeyboardOp, string>>();
        private bool _kbBusy;

        // ------------------------------------------------------------ inputs

        /// <summary>A remote key press or release (_hidC).</summary>
        public void Key(RemoteKey key, bool pressed) => Post("Key", () =>
        {
            if (!RequireReady(key.ToString())) return;
            _session.Hid((int)key, pressed);
        });

        public void Previous() => Post("Previous", () => Mcc(4, null, "Previous"));

        public void Next() => Post("Next", () => Mcc(3, null, "Next"));

        public void SkipBack() => Post("SkipBack", () => Mcc(7, -SkipSeconds, "SkipBack"));

        public void SkipForward() => Post("SkipForward", () => Mcc(7, SkipSeconds, "SkipForward"));

        public void FastForward(bool pressed) => Post("FastForward", () => Mcc(pressed ? 8 : 9, null, "FastForward"));

        public void Rewind(bool pressed) => Post("Rewind", () => Mcc(pressed ? 10 : 11, null, "Rewind"));

        public void KeyboardSet(string text) => Post("KeyboardSet", () => Kb(KeyboardOp.Set, text ?? ""));

        public void KeyboardAppend(string text) => Post("KeyboardAppend", () => Kb(KeyboardOp.Append, text ?? ""));

        public void KeyboardBackspace() => Post("KeyboardBackspace", () => Kb(KeyboardOp.Backspace, null));

        public void KeyboardClear() => Post("KeyboardClear", () => Kb(KeyboardOp.Clear, null));

        /// <summary>Opens the app in a 1-based slot.</summary>
        public void LaunchApp(int slot) => Post("LaunchApp", () => DoLaunchApp(slot));

        /// <summary>Chooses the app for a slot: a bundle id, app name, or "-" for none.</summary>
        public void AssignAppSlot(int slot, string text) => Post("AssignAppSlot", () => DoAssignAppSlot(slot, text));

        /// <summary>Asks the Apple TV for its app list again.</summary>
        public void RefreshApps() => Post("RefreshApps", FetchApps);

        // ------------------------------------------------------------ helpers

        private bool RequireReady(string label)
        {
            if (_state == State.Ready && _session != null) return true;
            Log(label + " ignored: not connected");
            return false;
        }

        private void Mcc(int code, double? skip, string label)
        {
            if (!RequireReady(label)) return;
            var c = new OpackDict();
            c["_mcc"] = (long)code;
            if (skip.HasValue) c["_skpS"] = skip.Value;
            _session.Request("_mcc", c, (_, err) =>
            {
                if (err != null) Log(label + " failed: " + err);
            });
        }

        // ------------------------------------------------------------ keyboard

        private void ShowKeyboard(bool active, string text)
        {
            _keyboardActive = active;
            ToView("Keyboard", v => v.Keyboard(active, text));
        }

        private void Kb(KeyboardOp op, string arg)
        {
            if (!RequireReady("keyboard")) return;
            _kbQueue.Add(new KeyValuePair<KeyboardOp, string>(op, arg));
            KbNext();
        }

        private void KbNext()
        {
            if (_kbBusy || _kbQueue.Count == 0) return;
            if (_state != State.Ready || _session == null)
            {
                _kbQueue.Clear();
                return;
            }
            var job = _kbQueue[0];
            _kbQueue.RemoveAt(0);
            var op = job.Key;
            string arg = job.Value;
            // Letters typed faster than the Apple TV answers go out together.
            if (op == KeyboardOp.Append)
            {
                while (_kbQueue.Count > 0 && _kbQueue[0].Key == KeyboardOp.Append)
                {
                    arg += _kbQueue[0].Value;
                    _kbQueue.RemoveAt(0);
                }
            }
            _kbBusy = true;
            int g = _generation;
            Keyboard.Run(_session, op, arg, (text, err) =>
            {
                if (g != _generation) return;
                _kbBusy = false;
                if (text == null)
                {
                    Log("keyboard: " + err);
                    if (err == "no text field")
                    {
                        ShowKeyboard(false, null);
                        _kbQueue.Clear();
                    }
                }
                else
                {
                    ShowKeyboard(true, text);
                }
                KbNext();
            });
        }

        // ------------------------------------------------------------ session events

        private void OnSessionCreated(Session session)
        {
            _kbQueue.Clear();
            _kbBusy = false;
            int g = _generation;
            session.OnEvent("_iMC", (content, _) =>
            {
                if (g != _generation) return;
                var d = content as OpackDict;
                object f = d == null ? null : d["_mcF"];
                if (f is long || f is int || f is OpackSized) ShowFlags((MediaFlags)((int)Opack.Int(f) & (int)MediaFlags.All));
            });
            session.OnEvent("_tiStarted", (content, _) =>
            {
                if (g != _generation) return;
                byte[] tiD = Keyboard.TiDOf(content);
                string text = null;
                if (tiD != null) Keyboard.ReadState(tiD, out byte[] uuid, out text);
                ShowKeyboard(true, text ?? "");
            });
            session.OnEvent("_tiStopped", (_, __) =>
            {
                if (g != _generation) return;
                ShowKeyboard(false, null);
            });
        }

        private void ShowFlags(MediaFlags flags)
        {
            _flags = flags;
            ToView("Availability", v => v.Availability(flags));
        }

        /// <summary>On disconnect: no availability, no keyboard.</summary>
        private void ClearFeedback()
        {
            if (_flags != MediaFlags.None) ShowFlags(MediaFlags.None);
            if (_keyboardActive) ShowKeyboard(false, null);
            _kbQueue.Clear();
            _kbBusy = false;
        }

        // ------------------------------------------------------------ apps

        private string AppsFile() => StorageKey() + "-apps.txt";

        private void LoadSlots()
        {
            if (_slots == null) _slots = new AppSlots(_appCount);
            _slots.Load(ReadFile(AppsFile()));
            ShowSlots();
        }

        private void SaveSlots()
        {
            string file = AppsFile();
            try
            {
                _files.Write(file, _slots.Save());
            }
            catch (Exception e)
            {
                Log("app slot file write failed: " + e.Message);
            }
        }

        private void ShowSlots()
        {
            for (int i = 1; i <= _appCount; i++)
            {
                string name = _slots.Slot(i).Name;
                int slot = i;
                ToView("AppSlot", v => v.AppSlot(slot, name));
            }
            var labels = new List<string>();
            foreach (var app in _slots.Installed())
            {
                if (labels.Count >= _appCount) break;
                labels.Add(app.Label);
            }
            int installed = _slots.Installed().Count;
            ToView("InstalledApps", v => v.InstalledApps(labels));
            ToView("AppCount", v => v.AppCount(installed));
        }

        private void FetchApps()
        {
            if (_appCount == 0) return;
            if (_state != State.Ready || _session == null)
            {
                Log("app list: not connected");
                return;
            }
            int g = _generation;
            _session.Request("FetchLaunchableApplicationsEvent", new OpackDict(), (msg, err) =>
            {
                if (g != _generation) return;
                if (msg == null)
                {
                    Log("app list failed: " + err);
                    return;
                }
                var list = new List<KeyValuePair<string, string>>();
                if (msg["_c"] is OpackDict apps)
                {
                    foreach (var kv in apps)
                        if (kv.Key is string id && kv.Value is string name)
                            list.Add(new KeyValuePair<string, string>(id, name));
                }
                Log("app list: " + list.Count.ToString(CultureInfo.InvariantCulture) + " apps");
                _slots.SetList(list);
                if (_slots.Prefill()) SaveSlots();
                ShowSlots();
            });
        }

        private void DoLaunchApp(int slot)
        {
            string label = "app " + slot.ToString(CultureInfo.InvariantCulture);
            if (!RequireReady(label)) return;
            var s = _slots.Slot(slot);
            if (s == null || !s.Installed)
            {
                Log(label + ": no installed app in this slot (" + (s == null ? "out of range" : s.Id ?? "empty") + ")");
                return;
            }
            var c = new OpackDict();
            c["_bundleID"] = s.Id;
            Log("opening " + s.Name);
            _session.Request("_launchApp", c, (_, err) =>
            {
                if (err != null) Log("opening " + s.Name + " failed: " + err);
            });
        }

        private void DoAssignAppSlot(int slot, string text)
        {
            if (_slots.Assign(slot, text)) SaveSlots();
            ShowSlots(); // also puts back a choice that is not an installed app
        }
    }
}
