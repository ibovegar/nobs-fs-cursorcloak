// The pilot's settings: saved as JSON in the data folder, changed from the window or the
// SimTools page (API). Every change goes through SettingsStore.Update, which clamps, saves and
// tells the listeners (the filter, the window, autostart).
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace NobsCursorCloak
{
    internal static class Limits
    {
        public const int RadiusMin = 1;
        public const int RadiusMax = 50;
        /// <summary>The circle diagram's edge, in px of mouse movement (the largest ring fits).</summary>
        public const int DiagramRangePx = 50;
        public const int HideAfterMin = 200;
        public const int HideAfterMax = 5000;
        public const int RecentreMin = 50;
        public const int RecentreMax = 2000;
    }

    internal sealed class Settings
    {
        /// <summary>The filter is on.</summary>
        public bool Enabled = true;
        /// <summary>Filter only while MSFS is the window in front (else everywhere).</summary>
        public bool SimOnly = true;
        /// <summary>The deadzone ring's radius, px of mouse movement.</summary>
        public int RadiusPx = 12;
        /// <summary>The cursor is held again this long after the mouse stops.</summary>
        public int HideAfterMs = 800;
        /// <summary>How fast the deadzone re-centres on a slow drift.</summary>
        public int RecentreMs = 250;
        /// <summary>Never filter while a mouse button is held (dragging a knob or lever).</summary>
        public bool PassWhileButtonHeld = true;
        /// <summary>Start with Windows (a Run entry in the registry, not saved in the file).</summary>
        public bool StartWithWindows;
        /// <summary>The processes that count as the sim.</summary>
        public string[] SimProcesses = { "FlightSimulator2024.exe", "FlightSimulator.exe" };
        /// <summary>Filter inside MSFS too, with the OpenXR layer (in VR, where the hook can't reach).</summary>
        public bool VrLayer = true;

        public Settings Clone()
        {
            var copy = (Settings)MemberwiseClone();
            copy.SimProcesses = (string[])SimProcesses.Clone();
            return copy;
        }

        public Dictionary<string, object> ToDictionary()
        {
            var d = new Dictionary<string, object>();
            d["enabled"] = Enabled;
            d["simOnly"] = SimOnly;
            d["radiusPx"] = RadiusPx;
            d["hideAfterMs"] = HideAfterMs;
            d["recentreMs"] = RecentreMs;
            d["passWhileButtonHeld"] = PassWhileButtonHeld;
            d["startWithWindows"] = StartWithWindows;
            d["simProcesses"] = SimProcesses;
            d["vrLayer"] = VrLayer;
            return d;
        }

        /// <summary>Applies the known keys of a (partial) JSON object; values are clamped.</summary>
        public void Apply(IDictionary<string, object> patch)
        {
            if (patch == null) return;
            object v;
            if (patch.TryGetValue("enabled", out v) && v is bool) Enabled = (bool)v;
            if (patch.TryGetValue("simOnly", out v) && v is bool) SimOnly = (bool)v;
            if (patch.TryGetValue("passWhileButtonHeld", out v) && v is bool) PassWhileButtonHeld = (bool)v;
            if (patch.TryGetValue("startWithWindows", out v) && v is bool) StartWithWindows = (bool)v;
            int n;
            if (TryInt(patch, "radiusPx", out n)) RadiusPx = n;
            if (TryInt(patch, "hideAfterMs", out n)) HideAfterMs = n;
            if (TryInt(patch, "recentreMs", out n)) RecentreMs = n;
            if (patch.TryGetValue("vrLayer", out v) && v is bool) VrLayer = (bool)v;
            if (patch.TryGetValue("simProcesses", out v) && v is object[])
            {
                var names = new List<string>();
                foreach (object o in (object[])v)
                {
                    var s = o as string;
                    if (!string.IsNullOrEmpty(s)) names.Add(s.Trim());
                }
                if (names.Count > 0) SimProcesses = names.ToArray();
            }
            Clamp();
        }

        public void Clamp()
        {
            RadiusPx = Math.Max(Limits.RadiusMin, Math.Min(Limits.RadiusMax, RadiusPx));
            HideAfterMs = Math.Max(Limits.HideAfterMin, Math.Min(Limits.HideAfterMax, HideAfterMs));
            RecentreMs = Math.Max(Limits.RecentreMin, Math.Min(Limits.RecentreMax, RecentreMs));
        }

        private static bool TryInt(IDictionary<string, object> patch, string key, out int value)
        {
            value = 0;
            object v;
            if (!patch.TryGetValue(key, out v) || v == null) return false;
            if (v is int) { value = (int)v; return true; }
            if (v is long) { value = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (long)v)); return true; }
            if (v is decimal) { value = (int)Math.Round((decimal)v); return true; }
            if (v is double) { value = (int)Math.Round((double)v); return true; }
            return false;
        }
    }

    internal sealed class SettingsStore
    {
        private readonly string path;
        private readonly object gate = new object();
        private Settings current;

        /// <summary>Raised after every change, on the thread that made it.</summary>
        public event Action<Settings> Changed;

        public SettingsStore(string path)
        {
            this.path = path;
            current = Load(path);
            current.StartWithWindows = Autostart.IsEnabled();
        }

        /// <summary>A copy of the current settings.</summary>
        public Settings Current
        {
            get { lock (gate) return current.Clone(); }
        }

        public Settings Update(Action<Settings> change)
        {
            Settings next;
            lock (gate)
            {
                next = current.Clone();
                change(next);
                next.Clamp();
                current = next;
                Save(path, next);
            }
            var handler = Changed;
            if (handler != null) handler(next.Clone());
            return next.Clone();
        }

        private static Settings Load(string path)
        {
            var settings = new Settings();
            try
            {
                if (File.Exists(path))
                {
                    var json = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path));
                    var patch = json as Dictionary<string, object>;
                    if (patch != null)
                    {
                        patch.Remove("startWithWindows");
                        settings.Apply(patch);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Line("Settings unreadable, using defaults: " + e.Message);
            }
            return settings;
        }

        private static void Save(string path, Settings settings)
        {
            try
            {
                var d = settings.ToDictionary();
                d.Remove("startWithWindows");
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception e)
            {
                Log.Line("Could not save settings: " + e.Message);
            }
        }
    }
}
