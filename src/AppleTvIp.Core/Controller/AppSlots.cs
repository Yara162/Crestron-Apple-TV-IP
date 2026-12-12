using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AppleTvIp.Core.Controller
{
    public sealed class AppEntry
    {
        public string BundleId;
        public string Name;
        /// <summary>The name, or "Name (bundle id)" when two apps share a name.</summary>
        public string Label;
    }

    public sealed class AppSlot
    {
        public string Id;
        public string Name;
        public bool Installed;
    }

    /// <summary>
    /// App button slots: which installed app each slot opens, pre-filling empty slots and the saved
    /// form (ported from src/plugin/apps.lua; the Q-SYS dropdown becomes text assignment).
    /// A slot's Id is null (never chosen), "-" (blank) or a bundle id.
    /// </summary>
    public sealed class AppSlots
    {
        public static readonly string[] Priority =
        {
            "com.apple.TVWatchList",   // TV
            "com.google.ios.youtube",  // YouTube
            "com.netflix.Netflix",     // Netflix
            "com.plexapp.plex",        // Plex
            "com.disney.disneyplus",   // Disney+
            "com.amazon.aiv.AIVApp",   // Prime Video
            "com.wbd.stream",          // HBO Max
            "com.hulu.plus",           // Hulu
            "com.cbsvideo.app",        // Paramount+
            "com.peacocktv.peacock",   // Peacock
            "com.apple.TVMusic",       // Music
            "com.spotify.client",      // Spotify
        };

        private readonly int _count;
        private readonly string[] _ids;
        private IList<KeyValuePair<string, string>> _list;
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _savedNames = new Dictionary<string, string>(StringComparer.Ordinal);

        public AppSlots(int count)
        {
            _count = count;
            _ids = new string[count + 1];
        }

        /// <summary>The Apple TV's apps (bundle id, name), in its order.</summary>
        public void SetList(IList<KeyValuePair<string, string>> bundleIdToName)
        {
            _list = bundleIdToName;
            _names.Clear();
            _labels.Clear();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var app in bundleIdToName)
            {
                _names[app.Key] = app.Value;
                seen[app.Value] = (seen.TryGetValue(app.Value, out int n) ? n : 0) + 1;
            }
            foreach (var app in bundleIdToName)
                _labels[app.Key] = seen[app.Value] > 1 ? app.Value + " (" + app.Key + ")" : app.Value;
        }

        /// <summary>Installed apps in pre-fill order: the Priority list first, then the Apple TV's order.</summary>
        public List<AppEntry> Installed()
        {
            var result = new List<AppEntry>();
            if (_list == null) return result;
            var used = new HashSet<string>(StringComparer.Ordinal);
            void Add(string id)
            {
                used.Add(id);
                result.Add(new AppEntry { BundleId = id, Name = _names[id], Label = _labels[id] });
            }
            foreach (string id in Priority)
                if (_names.ContainsKey(id) && !used.Contains(id)) Add(id);
            foreach (var app in _list)
                if (!used.Contains(app.Key)) Add(app.Key);
            return result;
        }

        /// <summary>Fills slots nobody chose (never a saved choice, never "-"); true if any changed.</summary>
        public bool Prefill()
        {
            if (_list == null) return false;
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 1; i <= _count; i++)
                if (_ids[i] != null) chosen.Add(_ids[i]);
            var candidates = new List<string>();
            foreach (var app in Installed())
                if (!chosen.Contains(app.BundleId)) candidates.Add(app.BundleId);
            bool changed = false;
            int k = 0;
            for (int i = 1; i <= _count && k < candidates.Count; i++)
            {
                if (_ids[i] == null) { _ids[i] = candidates[k++]; changed = true; }
            }
            return changed;
        }

        /// <summary>
        /// Text is trimmed; "-" blanks the slot (empty text is ignored); otherwise an exact bundle id, else a label, else a case-insensitive
        /// name (first match in <see cref="Installed"/> order). Unknown text is ignored (false).
        /// </summary>
        public bool Assign(int slot, string text)
        {
            if (slot < 1 || slot > _count || text == null) return false;
            text = text.Trim();
            if (text.Length == 0) return false; // SIMPL sends "" at startup: never blank a slot
            string id;
            if (text == "-")
            {
                id = "-";
            }
            else
            {
                id = null;
                var installed = Installed();
                foreach (var a in installed)
                    if (a.BundleId == text) { id = a.BundleId; break; }
                if (id == null)
                    foreach (var a in installed)
                        if (a.Label == text) { id = a.BundleId; break; }
                if (id == null)
                    foreach (var a in installed)
                        if (string.Equals(a.Name, text, StringComparison.OrdinalIgnoreCase)) { id = a.BundleId; break; }
                if (id == null && _list == null && text.IndexOf('.') >= 0 && !HasWhitespace(text)) id = text; // exact bundle id, before the list
                if (id == null) return false;
            }
            if (_ids[slot] == id) return false;
            _ids[slot] = id;
            return true;
        }

        private static bool HasWhitespace(string s)
        {
            foreach (char ch in s) if (char.IsWhiteSpace(ch)) return true;
            return false;
        }

        /// <summary>The slot (1-based), or null when out of range.</summary>
        public AppSlot Slot(int i)
        {
            if (i < 1 || i > _count) return null;
            string id = _ids[i];
            if (id == null || id == "-") return new AppSlot { Id = id, Name = "", Installed = false };
            _names.TryGetValue(id, out string name);
            if (name == null) _savedNames.TryGetValue(id, out name);
            // Until the Apple TV's list arrives, a saved app counts as installed.
            bool installed = _list == null || _names.ContainsKey(id);
            return new AppSlot { Id = id, Name = name ?? id, Installed = installed };
        }

        /// <summary>Lines "NN=id" with "\tname" after a known id, so names show before the list arrives.</summary>
        public string Save()
        {
            var sb = new StringBuilder();
            for (int i = 1; i <= _count; i++)
            {
                string id = _ids[i];
                if (id == null) continue;
                string name = null;
                if (id != "-" && !_names.TryGetValue(id, out name)) _savedNames.TryGetValue(id, out name);
                sb.Append(i.ToString("00", CultureInfo.InvariantCulture)).Append('=').Append(id);
                if (name != null) sb.Append('\t').Append(name);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        public void Load(string text)
        {
            if (text == null) return;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int eq = line.IndexOf('=');
                if (eq <= 0 || eq == line.Length - 1) continue;
                if (!int.TryParse(line.Substring(0, eq), NumberStyles.None, CultureInfo.InvariantCulture, out int slot)) continue;
                string rest = line.Substring(eq + 1);
                string id = rest, name = null;
                int tab = rest.IndexOf('\t');
                if (tab > 0 && tab < rest.Length - 1) { id = rest.Substring(0, tab); name = rest.Substring(tab + 1); }
                if (slot >= 1 && slot <= _count && id != "")
                {
                    _ids[slot] = id;
                    if (name != null) _savedNames[id] = name;
                }
            }
        }
    }
}
