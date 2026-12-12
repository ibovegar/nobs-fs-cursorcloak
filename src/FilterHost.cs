// The app's side of the filter. The filtering itself happens only inside MSFS, during its VR
// session, in the OpenXR layer (layer/): this side gives it the settings and reads back what it
// sees, for the window's diagram, the API and Calibrate (LayerLink, shared memory). The mouse is
// never held back anywhere else. Calibrating at the desk reads it (RawMouse) for those 5 s only.
using System;
using System.Collections.Generic;
using System.Threading;

namespace NobsCursorCloak
{
    internal sealed class FilterStatus
    {
        /// <summary>off (filter off), paused (MSFS isn't in VR), holding, following.</summary>
        public string State;
        /// <summary>The layer: waiting (MSFS isn't in VR), filtering, failed (it couldn't reach MSFS's mouse input).</summary>
        public string Layer;
        public double VibrationPx;
        /// <summary>The ring in use now, px: the set one, or wider in turbulence (in MSFS).</summary>
        public int RadiusNowPx;
        public long Blocked;
        public long Passed;
        public bool Calibrating;
        public int CalibrationRemainingMs;
        /// <summary>The last calibration's result, for the pilot ("Vibration up to 4.2 px: ring set to 7 px").</summary>
        public string CalibrationResult;
    }

    internal sealed class FilterHost : IDisposable
    {
        public const int CalibrationMs = 5000;

        private readonly SettingsStore store;
        private readonly LayerLink layer = new LayerLink();
        private volatile bool enabled;

        private Timer calibrationTimer;
        private int calibrationStartedAt;
        private volatile bool calibrating;
        private volatile string calibrationResult;
        /// <summary>A calibration at the desk (MSFS not in VR): its filter and the raw mouse reader.</summary>
        private volatile CloakFilter deskFilter;
        private RawMouse deskReader;

        public FilterHost(SettingsStore store)
        {
            this.store = store;
            ApplySettings(store.Current);
            store.Changed += s => ApplySettings(s);
        }

        /// <summary>Registers the layer with OpenXR (per user): MSFS loads it when it starts VR.</summary>
        public void Start()
        {
            LayerLink.Register(true, System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath));
        }

        private void ApplySettings(Settings s)
        {
            enabled = s.Enabled;
            layer.Apply(s);
        }

        /// <summary>MSFS runs its VR session with the layer filtering in it.</summary>
        private bool Live
        {
            get { return layer.Active && layer.VrSession; }
        }

        /// <summary>
        /// Measure the vibration for 5 s (hands off the mouse), then set the ring just outside it.
        /// With MSFS in VR: what the sim receives (the layer). At the desk: the mouse's raw input,
        /// only read (RawMouse), the same counts MSFS reads.
        /// </summary>
        public void Calibrate()
        {
            if (calibrating) return;
            calibrationResult = null;
            calibrationStartedAt = Environment.TickCount;
            if (Live)
            {
                layer.StartCalibration();
            }
            else
            {
                // At the desk: read the mouse (only read it) for the 5 s, through a filter of our own.
                var filter = new CloakFilter();
                var s = store.Current;
                filter.RadiusPx = s.RadiusPx;
                filter.HideAfterMs = s.HideAfterMs;
                filter.RecentreMs = s.RecentreMs;
                filter.PassWhileButtonHeld = s.PassWhileButtonHeld;
                filter.StartCalibration();
                deskFilter = filter;
                deskReader = new RawMouse(filter);
                deskReader.Start();
            }
            calibrating = true;
            calibrationTimer = new Timer(_ => FinishCalibration(), null, CalibrationMs, Timeout.Infinite);
        }

        private void FinishCalibration()
        {
            var filter = deskFilter;
            double peak;
            if (filter != null)
            {
                peak = filter.StopCalibration();
                deskReader.Stop();
                deskReader = null;
                deskFilter = null;
            }
            else
            {
                peak = layer.StopCalibration();
            }
            calibrating = false;
            if (calibrationTimer != null) calibrationTimer.Dispose();
            calibrationTimer = null;
            if (peak < 0.5)
            {
                calibrationResult = "No vibration measured: the ring is unchanged.";
                return;
            }
            int radius = RadiusForVibration(peak);
            store.Update(s => s.RadiusPx = radius);
            calibrationResult = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Vibration up to {0:0.0} px: ring set to {1} px.", peak, Math.Min(Limits.RadiusMax, radius));
        }

        /// <summary>The ring for a measured vibration: 30 % and 1 px outside it.</summary>
        public static int RadiusForVibration(double peak)
        {
            int radius = (int)Math.Ceiling(peak * 1.3 + 1);
            return Math.Max(Limits.RadiusMin, Math.Min(Limits.RadiusMax, radius));
        }

        public FilterStatus Status()
        {
            int now = Environment.TickCount;
            bool live = Live;
            var status = new FilterStatus();
            status.Layer = !layer.Loaded ? "waiting" : layer.Hooked != 1 ? "failed" : layer.VrSession ? "filtering" : "waiting";
            status.State = !enabled ? "off" : !live ? "paused" : layer.Following ? "following" : "holding";
            var desk = deskFilter;
            status.VibrationPx = desk != null ? desk.VibrationPeak(now) : live ? layer.VibrationPeak(now) : 0;
            int setRadius = store.Current.RadiusPx;
            int layerRadius = layer.RadiusNow;
            status.RadiusNowPx = live && layerRadius > setRadius ? layerRadius : setRadius;
            status.Blocked = layer.Blocked;
            status.Passed = layer.Passed;
            status.Calibrating = calibrating;
            status.CalibrationRemainingMs = calibrating
                ? Math.Max(0, CalibrationMs - unchecked(now - calibrationStartedAt))
                : 0;
            status.CalibrationResult = calibrationResult;
            return status;
        }

        public List<TrailPoint> Trail(int windowMs, int maxPoints)
        {
            var desk = deskFilter;
            if (desk != null) return desk.CopyTrail(Environment.TickCount, windowMs, maxPoints);
            if (!Live) return new List<TrailPoint>();
            return layer.Trail(Environment.TickCount, windowMs, maxPoints);
        }

        public void Dispose()
        {
            if (calibrationTimer != null) calibrationTimer.Dispose();
            if (deskReader != null) deskReader.Stop();
            // The layer in MSFS lets everything through from now on.
            layer.Dispose();
        }
    }
}
