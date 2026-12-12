// The filter's thread: a low-level mouse hook (WH_MOUSE_LL) and a foreground-window event
// hook, both serviced by this thread's own message loop at high priority, so the hook answers
// in microseconds whatever the window or the API are doing.
//
// The mouse hook is installed only while it is needed: filter on, and (by default) MSFS the
// window in front. Otherwise the thread sleeps in GetMessage and Windows never calls us for
// mouse input. Foreground changes arrive as events (no polling).
//
// It also decides when the mouse is turned off (MouseOffRule): the helper (src/Helper.cs) does
// it, and the wake button (src/ControllerButtons.cs) turns it back on. Their events arrive here
// as thread messages, so the rule has one thread. In "idle" mode a 4 Hz timer runs while the
// mouse could turn off by itself; never otherwise.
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

        /// <summary>The mouse is turned off now (the helper confirmed it).</summary>
        public bool MouseOff;
        /// <summary>HelperStates: unused, missing, starting, ready, failed.</summary>
        public string Helper;
        /// <summary>The one-time admin setup was done.</summary>
        public bool HelperInstalled;
        /// <summary>The running helper's version ("" until it answered).</summary>
        public string HelperVersion;
        public string HelperError;
        /// <summary>Why the mouse can't be turned off now, for the pilot; null when it can (or the feature is off).</summary>
        public string MouseOffBlocker;
        /// <summary>The wake button's controller is connected.</summary>
        public bool WakePresent;
        public bool PickingWakeButton;
        public int PickRemainingMs;
        /// <summary>How many mice would be turned off.</summary>
        public int Mice;
        /// <summary>The VR layer: off, waiting, filtering, failed.</summary>
        public string Layer;
        /// <summary>The MSFS process the layer is in (0: none yet).</summary>
        public uint LayerPid;
    }

    internal sealed class FilterHost : IDisposable
    {
        public const int CalibrationMs = 5000;
        private const uint WM_REFRESH = Native.WM_APP + 1;
        private const uint WM_WAKE_BUTTON = Native.WM_APP + 2;
        /// <summary>wParam 1: turn the mouse off, 0: on (the window or SimTools).</summary>
        private const uint WM_MOUSE = Native.WM_APP + 3;
        private const uint IdleTickMs = 250;

        private readonly CloakFilter filter = new CloakFilter();
        private readonly MouseOffRule mouseOff = new MouseOffRule();
        private readonly HelperClient helper = new HelperClient();
        private readonly ControllerButtons controllers = new ControllerButtons();
        private volatile string mouseOffMode = MouseOffModes.Never;
        private volatile int mouseOffAfterMs = 3000;
        /// <summary>The last deliberate move, click or wheel turn (hook thread; the system tick).</summary>
        private int lastActivityAt;
        private IntPtr idleTimer = IntPtr.Zero;
        private volatile int mice;
        /// <summary>The deadzone inside MSFS (the OpenXR layer), where the hook can't reach.</summary>
        private readonly LayerLink layer = new LayerLink();
        private bool? layerRegistered;
        private volatile bool calibratingLayer;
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
            helper.Changed += () => Post(WM_REFRESH, 0);
            controllers.Changed += () => Post(WM_REFRESH, 0);
            controllers.WakePressed += () => Post(WM_WAKE_BUTTON, 0);
            controllers.Picked += (id, name, button) => store.Update(s =>
            {
                s.WakeDevice = id;
                s.WakeDeviceName = name;
                s.WakeButton = button;
            });
        }

        private void Post(uint message, int wParam)
        {
            if (threadId != 0) Native.PostThreadMessage(threadId, message, new IntPtr(wParam), IntPtr.Zero);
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
            controllers.Start();
            helper.Start();
            CountMice();
            RegisterLayer(store.Current.VrLayer);
        }

        /// <summary>Registers the VR layer with OpenXR (or removes it) when the setting changes.</summary>
        private void RegisterLayer(bool on)
        {
            if (layerRegistered == on) return;
            layerRegistered = on;
            LayerLink.Register(on, System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath));
        }

        /// <summary>MSFS is in front and the layer filters inside it: the diagram shows what it sees.</summary>
        private bool UseLayer
        {
            get { return simInFront && layer.Active; }
        }

        private void CountMice()
        {
            try { mice = MouseDevices.HidMice().Count; }
            catch (Exception e) { Log.Line("Could not list the mice: " + e.Message); }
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
            mouseOffMode = s.MouseOff;
            mouseOffAfterMs = s.MouseOffAfterMs;
            controllers.Configure(s.WakeDevice, s.WakeButton);
            layer.Apply(s);
            if (layerRegistered.HasValue) RegisterLayer(s.VrLayer);
            lastForegroundPid = 0;
            Post(WM_REFRESH, 0);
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
                if (msg.message == WM_REFRESH)
                {
                    Refresh(Native.GetForegroundWindow());
                }
                else if (msg.message == WM_WAKE_BUTTON)
                {
                    mouseOff.Toggle(Environment.TickCount);
                    UpdateMouseOff();
                }
                else if (msg.message == WM_MOUSE)
                {
                    if (msg.wParam != IntPtr.Zero) mouseOff.TurnOff();
                    else mouseOff.TurnOn(Environment.TickCount);
                    UpdateMouseOff();
                }
                else if (msg.message == Native.WM_TIMER && msg.hwnd == IntPtr.Zero && msg.wParam == idleTimer)
                {
                    if (mouseOff.Tick(Environment.TickCount, lastActivityAt, filter.Following)) UpdateMouseOff();
                }
            }

            SetIdleTimer(false);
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
            UpdateMouseOff();
        }

        /// <summary>Hook thread: may the mouse be off now; tell the helper and the controllers.</summary>
        private void UpdateMouseOff()
        {
            int now = Environment.TickCount;
            string mode = mouseOffMode;
            mouseOff.Mode = mode;
            mouseOff.AfterMs = mouseOffAfterMs;
            bool feature = mode != MouseOffModes.Never;
            helper.Use(feature);
            bool able = feature && simInFront && helper.Ready && controllers.WakePresent &&
                        (mode == MouseOffModes.Button || hookActive);
            mouseOff.SetAble(able, now);
            controllers.Listen(feature && simInFront && helper.Ready);
            helper.SetMouseOff(mouseOff.Off);
            SetIdleTimer(mouseOff.NeedsTicks);
        }

        private void SetIdleTimer(bool on)
        {
            if (on && idleTimer == IntPtr.Zero)
            {
                idleTimer = Native.SetTimer(IntPtr.Zero, IntPtr.Zero, IdleTickMs, IntPtr.Zero);
            }
            else if (!on && idleTimer != IntPtr.Zero)
            {
                Native.KillTimer(IntPtr.Zero, idleTimer);
                idleTimer = IntPtr.Zero;
            }
        }

        /// <summary>Why the mouse can't be turned off now (any thread; for the window and the API).</summary>
        private string MouseOffBlocker()
        {
            string mode = mouseOffMode;
            if (mode == MouseOffModes.Never) return null;
            switch (helper.State)
            {
                case HelperStates.Missing: return "Needs the one-time admin setup.";
                case HelperStates.Failed: return "The helper didn't start: " + (helper.LastError ?? "see the log") + ".";
                case HelperStates.Ready: break;
                default: return "Starting the helper…";
            }
            if (store.Current.WakeButton <= 0) return "Pick a wake button first.";
            if (!controllers.WakePresent) return "The wake button's controller isn't connected.";
            if (!simInFront) return "Waits for MSFS to be the window in front.";
            if (mode == MouseOffModes.Idle && !hookActive) return "Needs the filter on.";
            return null;
        }

        /// <summary>The window or SimTools: turn the mouse off (when it may be) or on.</summary>
        public void SetMouseOff(bool off)
        {
            Post(WM_MOUSE, off ? 1 : 0);
        }

        /// <summary>The next button pressed on a controller (within 10 s) becomes the wake button.</summary>
        public void PickWakeButton()
        {
            controllers.StartPick();
        }

        /// <summary>The window: after the admin setup, look for the helper again.</summary>
        public void RecheckHelper()
        {
            helper.Recheck();
            CountMice();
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
                        if (Native.GetCursorPos(out cursor))
                        {
                            if (!filter.OnMove(time, x - cursor.X, y - cursor.Y)) return new IntPtr(1);
                            lastActivityAt = time;
                        }
                    }
                }
                else if (message == Native.WM_LBUTTONDOWN || message == Native.WM_RBUTTONDOWN ||
                         message == Native.WM_MBUTTONDOWN || message == Native.WM_XBUTTONDOWN)
                {
                    filter.OnButton(true);
                    lastActivityAt = Environment.TickCount;
                }
                else if (message == Native.WM_MOUSEWHEEL || message == Native.WM_MOUSEHWHEEL)
                {
                    lastActivityAt = Environment.TickCount;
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
            if (filter.Calibrating || calibratingLayer) return;
            calibrationResult = null;
            calibrationStartedAt = Environment.TickCount;
            // In MSFS with the layer: measure what the sim receives.
            if (UseLayer)
            {
                calibratingLayer = true;
                layer.StartCalibration();
            }
            else
            {
                filter.StartCalibration();
            }
            calibrationTimer = new Timer(_ => FinishCalibration(), null, CalibrationMs, Timeout.Infinite);
        }

        private void FinishCalibration()
        {
            bool fromLayer = calibratingLayer;
            double peak = fromLayer ? layer.StopCalibration() : filter.StopCalibration();
            calibratingLayer = false;
            if (calibrationTimer != null) calibrationTimer.Dispose();
            calibrationTimer = null;
            if (!fromLayer && !hookActive)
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
            bool useLayer = UseLayer;
            status.HookActive = hookActive;
            status.SimInFront = simInFront;
            status.Tuning = ownInFront && hookActive;
            status.Layer = LayerState();
            status.LayerPid = layer.LayerPid;
            if (useLayer)
            {
                status.State = !enabled ? "off" : layer.Following ? "following" : "holding";
                status.VibrationPx = layer.VibrationPeak(now);
                status.Blocked = layer.Blocked;
                status.Passed = layer.Passed;
            }
            else
            {
                status.State = !enabled ? "off" : !hookActive ? "paused" : filter.Following ? "following" : "holding";
                status.VibrationPx = hookActive ? filter.VibrationPeak(now) : 0;
                status.Blocked = filter.Blocked;
                status.Passed = filter.Passed;
            }
            status.Calibrating = filter.Calibrating || calibratingLayer;
            status.CalibrationRemainingMs = status.Calibrating
                ? Math.Max(0, CalibrationMs - unchecked(now - calibrationStartedAt))
                : 0;
            status.CalibrationResult = calibrationResult;
            status.MouseOff = helper.MouseIsOff;
            status.Helper = helper.State;
            status.HelperInstalled = helper.Installed;
            status.HelperVersion = helper.HelperVersion;
            status.HelperError = helper.LastError;
            status.MouseOffBlocker = MouseOffBlocker();
            status.WakePresent = controllers.WakePresent;
            status.PickingWakeButton = controllers.Picking;
            status.PickRemainingMs = controllers.PickRemainingMs;
            status.Mice = mice;
            return status;
        }

        public List<TrailPoint> Trail(int windowMs, int maxPoints)
        {
            if (UseLayer) return layer.Trail(Environment.TickCount, windowMs, maxPoints);
            if (!hookActive) return new List<TrailPoint>();
            return filter.CopyTrail(Environment.TickCount, windowMs, maxPoints);
        }

        /// <summary>
        /// The VR layer: off (the setting), waiting (not loaded: MSFS isn't in VR), filtering (in
        /// MSFS, its hook in), or failed (loaded, but it couldn't reach MSFS's mouse input).
        /// </summary>
        private string LayerState()
        {
            if (!store.Current.VrLayer) return "off";
            if (!layer.Loaded) return "waiting";
            return layer.Hooked == 1 ? "filtering" : "failed";
        }

        public void Dispose()
        {
            if (threadId != 0) Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (thread != null) thread.Join(2000);
            controllers.Dispose();
            // Closes the pipe: the helper turns the mouse back on and exits.
            helper.Dispose();
            // The layer in MSFS lets everything through from now on.
            layer.Dispose();
        }
    }
}
