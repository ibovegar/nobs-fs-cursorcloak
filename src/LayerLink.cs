// The link to the OpenXR layer (layer/): the deadzone inside MSFS, where it can hold back the
// raw input the sim reads (the mouse hook can't). This side:
//
//   - registers the layer with OpenXR for this user (HKCU, no admin): OpenXR then loads it into
//     MSFS when the sim starts VR. Turned off, the registration is removed.
//   - shares memory with it (layer/src/shared.h, the same layout by offsets): the settings
//     (and this process's id: while it runs, the layer filters), and what the layer sees (its
//     counts, whether it follows, and the trail the diagram draws).
//
// Reading the trail copies 64 KB: only when the window or SimTools asks.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NobsCursorCloak
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct LayerTrailPoint
    {
        public float X;
        public float Y;
        public int Passed;
        public uint T;
    }

    internal sealed class LayerLink : IDisposable
    {
        public const string MapName = @"Local\NobsCursorCloak.Layer.2";
        public const string ManifestFile = "nobs-cursorcloak-layer.json";
        private const string ImplicitLayersKey = @"SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit";
        public const uint Magic = 0x4C43434E;
        public const int Version = 2;
        public const int TrailSize = 4096;
        public const int Size = 128 + TrailSize * 16;

        // Offsets: layer/src/shared.h.
        private const int OffMagic = 0, OffVersion = 4, OffAppPid = 8, OffEnabled = 12, OffRadius = 16,
            OffHideAfter = 20, OffRecentre = 24, OffPassWhileButton = 28, OffAdaptive = 32,
            OffCalibrating = 36, OffSmoothing = 40, OffVrSession = 44, OffLayerPid = 48, OffHooked = 52, OffLastPacket = 56, OffFollowing = 60,
            OffBlocked = 64, OffPassed = 72, OffCalibrationPeak = 80, OffTrailHead = 88,
            OffTrailCount = 92, OffRadiusNow = 96, OffTrail = 128;

        private readonly MemoryMappedFile map;
        private readonly MemoryMappedViewAccessor view;
        private readonly object gate = new object();
        private readonly LayerTrailPoint[] copy = new LayerTrailPoint[TrailSize];
        private readonly float[] trailX = new float[TrailSize];
        private readonly float[] trailY = new float[TrailSize];
        private readonly bool[] trailPassed = new bool[TrailSize];
        private readonly int[] trailT = new int[TrailSize];
        private uint watchedPid;
        private Process watched;

        public LayerLink()
        {
            try
            {
                map = MemoryMappedFile.CreateOrOpen(MapName, Size);
                view = map.CreateViewAccessor(0, Size);
                view.Write(OffVersion, Version);
                view.Write(OffAppPid, (uint)Process.GetCurrentProcess().Id);
                view.Write(OffMagic, Magic);
            }
            catch (Exception e)
            {
                Log.Line("The VR layer's shared memory failed: " + e.Message);
                view = null;
            }
        }

        public void Apply(Settings s)
        {
            if (view == null) return;
            view.Write(OffRadius, s.RadiusPx);
            view.Write(OffHideAfter, s.HideAfterMs);
            view.Write(OffRecentre, s.RecentreMs);
            view.Write(OffPassWhileButton, s.PassWhileButtonHeld ? 1 : 0);
            view.Write(OffAdaptive, s.Adaptive ? 1 : 0);
            view.Write(OffSmoothing, s.SmoothingPct);
            view.Write(OffEnabled, s.Enabled ? 1 : 0);
        }

        /// <summary>The layer is in a running MSFS and its hook is in (any thread).</summary>
        public bool Active
        {
            get { return view != null && view.ReadInt32(OffHooked) == 1 && LayerAlive(); }
        }

        /// <summary>The layer is in a running MSFS (hooked or not).</summary>
        public bool Loaded
        {
            get { return view != null && LayerAlive(); }
        }

        /// <summary>1: hooked; 0: GetRawInputData not found in MSFS; -1: the patch failed.</summary>
        public int Hooked { get { return view == null ? 0 : view.ReadInt32(OffHooked); } }

        public uint LayerPid { get { return view == null ? 0 : view.ReadUInt32(OffLayerPid); } }

        private bool LayerAlive()
        {
            uint pid = view.ReadUInt32(OffLayerPid);
            if (pid == 0) return false;
            lock (gate)
            {
                if (pid != watchedPid)
                {
                    if (watched != null) watched.Dispose();
                    watched = null;
                    watchedPid = pid;
                    try { watched = Process.GetProcessById((int)pid); }
                    catch { watched = null; }
                }
                if (watched == null) return false;
                try { return !watched.HasExited; }
                catch { return false; }
            }
        }

        /// <summary>MSFS runs its VR session (the layer filters only then).</summary>
        public bool VrSession { get { return view != null && view.ReadInt32(OffVrSession) != 0; } }

        public bool Following { get { return view != null && view.ReadInt32(OffFollowing) != 0; } }

        /// <summary>The ring in use in MSFS now, px (grown in turbulence), 0 before the first move.</summary>
        public int RadiusNow { get { return view == null ? 0 : view.ReadInt32(OffRadiusNow); } }
        public long Blocked { get { return view == null ? 0 : view.ReadInt64(OffBlocked); } }
        public long Passed { get { return view == null ? 0 : view.ReadInt64(OffPassed); } }

        public void StartCalibration()
        {
            if (view != null) view.Write(OffCalibrating, 1);
        }

        public double StopCalibration()
        {
            if (view == null) return 0;
            view.Write(OffCalibrating, 0);
            return view.ReadDouble(OffCalibrationPeak);
        }

        /// <summary>Copies the layer's trail into arrays CloakFilter's readers take.</summary>
        private void Snapshot(out int head, out int count)
        {
            head = view.ReadInt32(OffTrailHead);
            count = Math.Min(TrailSize, Math.Max(0, view.ReadInt32(OffTrailCount)));
            if (head < 0 || head >= TrailSize) count = 0;
            if (count == 0) return;
            view.ReadArray(OffTrail, copy, 0, TrailSize);
            for (int i = 0; i < TrailSize; i++)
            {
                trailX[i] = copy[i].X;
                trailY[i] = copy[i].Y;
                trailPassed[i] = copy[i].Passed != 0;
                trailT[i] = unchecked((int)copy[i].T);
            }
        }

        public List<TrailPoint> Trail(int now, int windowMs, int maxPoints)
        {
            if (view == null) return new List<TrailPoint>();
            lock (gate)
            {
                int head, count;
                Snapshot(out head, out count);
                return CloakFilter.TrailOf(trailX, trailY, trailPassed, trailT, head, count, now, windowMs, maxPoints);
            }
        }

        public double VibrationPeak(int now)
        {
            if (view == null) return 0;
            lock (gate)
            {
                int head, count;
                Snapshot(out head, out count);
                return CloakFilter.PeakOf(trailX, trailY, trailPassed, trailT, head, count, now);
            }
        }

        /// <summary>
        /// Registers the layer with OpenXR for this user (on), or removes it (off). Other copies
        /// of it (another install, a development build) are removed, so MSFS loads one.
        /// </summary>
        public static void Register(bool on, string appDir)
        {
            string manifest = Path.Combine(appDir, ManifestFile);
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(ImplicitLayersKey))
                {
                    if (key == null) return;
                    foreach (string name in key.GetValueNames())
                    {
                        bool ours = name.EndsWith("\\" + ManifestFile, StringComparison.OrdinalIgnoreCase);
                        if (ours && (!on || !string.Equals(name, manifest, StringComparison.OrdinalIgnoreCase)))
                        {
                            key.DeleteValue(name, false);
                            Log.Line("VR layer unregistered: " + name);
                        }
                    }
                    if (on && File.Exists(manifest))
                    {
                        object current = key.GetValue(manifest);
                        if (!(current is int) || (int)current != 0)
                        {
                            // 0: enabled (the loader's convention).
                            key.SetValue(manifest, 0, RegistryValueKind.DWord);
                            Log.Line("VR layer registered: " + manifest);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Line("Could not register the VR layer: " + e.Message);
            }
        }

        public void Dispose()
        {
            if (view != null)
            {
                // The layer lets everything through from now on.
                view.Write(OffEnabled, 0);
                view.Write(OffAppPid, 0u);
                view.Dispose();
            }
            if (map != null) map.Dispose();
            lock (gate)
            {
                if (watched != null) watched.Dispose();
                watched = null;
            }
        }
    }
}
