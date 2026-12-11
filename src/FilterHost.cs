// The filter's thread: a low-level mouse hook (WH_MOUSE_LL) and a foreground-window event
// hook, both serviced by this thread's own message loop at high priority, so the hook answers
// in microseconds whatever the window or the API are doing.
//
// The mouse hook is installed only while it is needed: filter on, and (by default) MSFS the
// window in front. Otherwise the thread sleeps in GetMessage and Windows never calls us for
// mouse input. Foreground changes arrive as events (no polling).
using System;
using System.Collections.Generic;
using System.Threading;

namespace NobsCursorCloak
{
    internal sealed class FilterStatus
    {
        /// <summary>off (filter off), paused (MSFS not in front), holding, following.</summary>
        public string State;
        public bool HookActive;
        public bool SimInFront;
        /// <summary>The CursorCloak window is in front and filtering, to tune it at the desk.</summary>
        public bool Tuning;
        public double VibrationPx;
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
        private const uint WM_REFRESH = Native.WM_APP + 1;

        private readonly CloakFilter filter = new CloakFilter();
        private readonly SettingsStore store;
        private readonly ManualResetEvent ready = new ManualResetEvent(false);
        private Thread thread;
        private uint threadId;

        // Kept in fields so the garbage collector never frees a delegate Windows still calls.
        private Native.LowLevelMouseProc mouseProc;
        private Native.WinEventProc foregroundProc;
        private IntPtr mouseHook = IntPtr.Zero;
        private IntPtr foregroundHook = IntPtr.Zero;

        private volatile bool enabled;
        private volatile bool simOnly;
        private volatile string[] simProcesses = new string[0];
        private volatile bool simInFront;
        /// <summary>Our own window is in front: filter there too, so it can be tuned at the desk.</summary>
        private volatile bool ownInFront;
        private readonly uint ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        private volatile bool hookActive;
        private uint lastForegroundPid;

        private Timer calibrationTimer;
        private int calibrationStartedAt;
        private volatile string calibrationResult;

        public FilterHost(SettingsStore store)
        {
            this.store = store;
            ApplySettings(store.Current);
            store.Changed += s => ApplySettings(s);
        }

        public CloakFilter Filter { get { return filter; } }

        public void Start()
        {
            thread = new Thread(Run);
            thread.Name = "CursorCloak mouse filter";
            thread.IsBackground = true;
            thread.Priority = ThreadPriority.Highest;
            thread.Start();
            ready.WaitOne(5000);
        }

        private void ApplySettings(Settings s)
        {
            filter.RadiusPx = s.RadiusPx;
            filter.HideAfterMs = s.HideAfterMs;
            filter.RecentreMs = s.RecentreMs;
            filter.PassWhileButtonHeld = s.PassWhileButtonHeld;
            simProcesses = s.SimProcesses;
            enabled = s.Enabled;
            simOnly = s.SimOnly;
            lastForegroundPid = 0;
            if (threadId != 0) Native.PostThreadMessage(threadId, WM_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }

        private void Run()
        {
            threadId = Native.GetCurrentThreadId();
            mouseProc = MouseProc;
            foregroundProc = OnForeground;
            foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, foregroundProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            Refresh(Native.GetForegroundWindow());
            ready.Set();

            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_REFRESH) Refresh(Native.GetForegroundWindow());
            }

            RemoveMouseHook();
            if (foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(foregroundHook);
        }

        private void OnForeground(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
            uint thread, uint time)
        {
            Refresh(hwnd);
        }

        /// <summary>Hook thread: is the sim in front, and should the mouse hook be in?</summary>
        private void Refresh(IntPtr foreground)
        {
            uint pid = 0;
            if (foreground != IntPtr.Zero) Native.GetWindowThreadProcessId(foreground, out pid);
            if (pid != lastForegroundPid)
            {
                lastForegroundPid = pid;
                ownInFront = pid == ownPid;
                simInFront = pid != 0 && !ownInFront && IsSim(Native.ProcessFileName(pid));
            }

            bool want = enabled && (!simOnly || simInFront || ownInFront);
            if (want && mouseHook == IntPtr.Zero)
            {
                filter.Reset();
                mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, Native.GetModuleHandle(null), 0);
                hookActive = mouseHook != IntPtr.Zero;
                if (!hookActive) Log.Line("Could not install the mouse hook (error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ")");
            }
            else if (!want && mouseHook != IntPtr.Zero)
            {
                RemoveMouseHook();
            }
        }

        private bool IsSim(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            foreach (string name in simProcesses)
            {
                if (string.Equals(name, exe, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void RemoveMouseHook()
        {
            if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
            hookActive = false;
        }

        /// <summary>The hot path: called by Windows for every mouse event while the hook is in. No allocations.</summary>
        private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int message = wParam.ToInt32();
                if (message == Native.WM_MOUSEMOVE)
                {
                    int flags = System.Runtime.InteropServices.Marshal.ReadInt32(lParam, Native.LL_FLAGS);
                    // Software-made movement (another tool, a VR controller laser) always passes.
                    if ((flags & Native.LLMHF_INJECTED) == 0)
                    {
                        int x = System.Runtime.InteropServices.Marshal.ReadInt32(lParam, Native.LL_PT_X);
                        int y = System.Runtime.InteropServices.Marshal.ReadInt32(lParam, Native.LL_PT_Y);
                        int time = System.Runtime.InteropServices.Marshal.ReadInt32(lParam, Native.LL_TIME);
                        Native.POINT cursor;
                        if (Native.GetCursorPos(out cursor) && !filter.OnMove(time, x - cursor.X, y - cursor.Y))
                        {
                            return new IntPtr(1);
                        }
                    }
                }
                else if (message == Native.WM_LBUTTONDOWN || message == Native.WM_RBUTTONDOWN ||
                         message == Native.WM_MBUTTONDOWN || message == Native.WM_XBUTTONDOWN)
                {
                    filter.OnButton(true);
                }
                else if (message == Native.WM_LBUTTONUP || message == Native.WM_RBUTTONUP ||
                         message == Native.WM_MBUTTONUP || message == Native.WM_XBUTTONUP)
                {
                    filter.OnButton(false);
                }
            }
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        /// <summary>
        /// Measure the vibration for 5 s (hands off the mouse), then set the ring just outside it.
        /// </summary>
        public void Calibrate()
        {
            if (filter.Calibrating) return;
            calibrationResult = null;
            calibrationStartedAt = Environment.TickCount;
            filter.StartCalibration();
            calibrationTimer = new Timer(_ => FinishCalibration(), null, CalibrationMs, Timeout.Infinite);
        }

        private void FinishCalibration()
        {
            double peak = filter.StopCalibration();
            if (calibrationTimer != null) calibrationTimer.Dispose();
            calibrationTimer = null;
            if (!hookActive)
            {
                calibrationResult = "Nothing measured: the filter wasn't active (is MSFS in front?).";
                return;
            }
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
            var status = new FilterStatus();
            status.HookActive = hookActive;
            status.SimInFront = simInFront;
            status.Tuning = ownInFront && hookActive;
            status.State = !enabled ? "off" : !hookActive ? "paused" : filter.Following ? "following" : "holding";
            status.VibrationPx = hookActive ? filter.VibrationPeak(now) : 0;
            status.Blocked = filter.Blocked;
            status.Passed = filter.Passed;
            status.Calibrating = filter.Calibrating;
            status.CalibrationRemainingMs = filter.Calibrating
                ? Math.Max(0, CalibrationMs - unchecked(now - calibrationStartedAt))
                : 0;
            status.CalibrationResult = calibrationResult;
            return status;
        }

        public List<TrailPoint> Trail(int windowMs, int maxPoints)
        {
            if (!hookActive) return new List<TrailPoint>();
            return filter.CopyTrail(Environment.TickCount, windowMs, maxPoints);
        }

        public void Dispose()
        {
            if (threadId != 0) Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (thread != null) thread.Join(2000);
        }
    }
}
