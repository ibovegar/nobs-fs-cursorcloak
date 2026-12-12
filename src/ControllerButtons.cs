// The wake button: a button on a game controller (HOTAS, yoke, panel), read through raw input
// on its own thread with a message-only window, so it is seen while MSFS is in front. Nothing
// is polled.
//
// Registered for input only while it is needed: the mouse can be turned off (MSFS in front,
// the feature on), or a button is being picked. Then Windows sends this thread every report of
// every joystick, gamepad and multi-axis controller (each a few hundred a second while it is
// touched). A report from another controller is dropped after one copy; the wake button's is
// read into buffers made once: nothing is allocated per report.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NobsCursorCloak
{
    internal sealed class ControllerButtons : IDisposable
    {
        public const int PickMs = 10000;

        private const int WM_INPUT = 0x00FF;
        private const int WM_INPUT_DEVICE_CHANGE = 0x00FE;
        private const int WM_TIMER = 0x0113;
        private const int WM_UPDATE = 0x8000 + 10;
        private const int PickTimer = 1;

        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_PREPARSEDDATA = 0x20000005;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIM_TYPEHID = 2;
        private const uint RIDEV_REMOVE = 0x00000001;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_DEVNOTIFY = 0x00002000;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;
        private const ushort UsagePageButton = 0x09;
        private const int BufferSize = 4096;
        private const int MaxUsages = 256;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST
        {
            public IntPtr Device;
            public uint Type;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint Type;
            public uint Size;
            public IntPtr Device;
            public IntPtr WParam;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);

        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
        private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);

        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)]
        private static extern uint GetRawInputDeviceName(IntPtr device, uint command, StringBuilder data, ref uint size);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
            [Out] ushort[] usages, ref uint usageLength, IntPtr preparsed, IntPtr report, uint reportLength);

        [DllImport("hid.dll")]
        private static extern bool HidD_GetProductString(IntPtr file, byte[] buffer, uint length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation,
            uint flags, IntPtr template);

        [DllImport("user32.dll")]
        private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr func);

        [DllImport("user32.dll")]
        private static extern bool KillTimer(IntPtr hwnd, IntPtr id);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref Native.MSG msg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Native.MSG msg);

        /// <summary>A controller seen while picking, or the wake button's.</summary>
        private sealed class Device
        {
            public IntPtr Handle;
            public string Id;
            public IntPtr Preparsed;
            /// <summary>Picking: the buttons down in its last report (null before the first).</summary>
            public HashSet<int> Down;
        }

        private readonly uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
        private readonly IntPtr buffer = Marshal.AllocHGlobal(BufferSize);
        private readonly ushort[] usages = new ushort[MaxUsages];
        private readonly ManualResetEvent ready = new ManualResetEvent(false);
        private Thread thread;
        private InputWindow window;

        // Asked for (any thread).
        private volatile string wakeId = "";
        private volatile int wakeButton;
        private volatile bool listen;
        private volatile bool pickWanted;

        // The controller thread's.
        private bool registered;
        private Device wake;
        private bool wakeDown;
        private readonly Dictionary<IntPtr, Device> picking = new Dictionary<IntPtr, Device>();
        private volatile bool isPicking;
        private int pickStartedAt;
        private volatile bool wakePresent;

        /// <summary>The wake button was pressed (the controller thread).</summary>
        public event Action WakePressed;
        /// <summary>A button was picked: controller id, its name, the button (the controller thread).</summary>
        public event Action<string, string, int> Picked;
        /// <summary>Presence or picking changed (the controller thread).</summary>
        public event Action Changed;

        /// <summary>The wake button's controller is connected.</summary>
        public bool WakePresent { get { return wakePresent; } }
        public bool Picking { get { return isPicking; } }

        public int PickRemainingMs
        {
            get { return isPicking ? Math.Max(0, PickMs - unchecked(Environment.TickCount - pickStartedAt)) : 0; }
        }

        public void Start()
        {
            thread = new Thread(Run);
            thread.Name = "CursorCloak controller buttons";
            thread.IsBackground = true;
            thread.Start();
            ready.WaitOne(5000);
        }

        public void Configure(string deviceId, int button)
        {
            wakeId = deviceId ?? "";
            wakeButton = button;
            Post();
        }

        /// <summary>Read the wake button (the mouse can be turned off now).</summary>
        public void Listen(bool on)
        {
            if (listen == on) return;
            listen = on;
            Post();
        }

        /// <summary>The next button pressed on any controller becomes the wake button (10 s).</summary>
        public void StartPick()
        {
            pickWanted = true;
            Post();
        }

        private void Post()
        {
            var w = window;
            if (w != null && w.Handle != IntPtr.Zero) PostMessage(w.Handle, WM_UPDATE, IntPtr.Zero, IntPtr.Zero);
        }

        private void Run()
        {
            window = new InputWindow(this);
            var cp = new CreateParams();
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE: a message-only window
            window.CreateHandle(cp);
            Update();
            ready.Set();

            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            SetRegistered(false);
            window.DestroyHandle();
            FreeDevices();
        }

        private sealed class InputWindow : NativeWindow
        {
            private readonly ControllerButtons owner;

            public InputWindow(ControllerButtons owner)
            {
                this.owner = owner;
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_INPUT:
                        owner.OnInput(m.LParam);
                        break;
                    case WM_INPUT_DEVICE_CHANGE:
                        owner.FindWake();
                        break;
                    case WM_UPDATE:
                        owner.Update();
                        return;
                    case WM_TIMER:
                        if (m.WParam.ToInt32() == PickTimer) owner.StopPick();
                        return;
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>Applies what was asked for: the wake button, listening, picking.</summary>
        private void Update()
        {
            if (pickWanted)
            {
                pickWanted = false;
                FreePicking();
                isPicking = true;
                pickStartedAt = Environment.TickCount;
                SetTimer(window.Handle, new IntPtr(PickTimer), PickMs, IntPtr.Zero);
            }
            FindWake();
            SetRegistered(listen || isPicking);
            Raise();
        }

        private void StopPick()
        {
            KillTimer(window.Handle, new IntPtr(PickTimer));
            isPicking = false;
            FreePicking();
            SetRegistered(listen);
            Raise();
        }

        private void SetRegistered(bool on)
        {
            if (on == registered) return;
            var devices = new RAWINPUTDEVICE[3];
            ushort[] kinds = { 0x04, 0x05, 0x08 }; // joystick, gamepad, multi-axis controller
            for (int i = 0; i < kinds.Length; i++)
            {
                devices[i].UsagePage = 0x01;
                devices[i].Usage = kinds[i];
                devices[i].Flags = on ? RIDEV_INPUTSINK | RIDEV_DEVNOTIFY : RIDEV_REMOVE;
                devices[i].Target = on ? window.Handle : IntPtr.Zero;
            }
            if (RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            {
                registered = on;
                wakeDown = false;
            }
            else
            {
                Log.Line("Could not " + (on ? "read" : "stop reading") + " the controllers (error " + Marshal.GetLastWin32Error() + ")");
            }
        }

        /// <summary>Looks for the wake button's controller among those connected.</summary>
        private void FindWake()
        {
            string id = wakeId;
            bool wasPresent = wakePresent;
            if (wake != null && (wake.Id != id || !Connected(wake.Handle)))
            {
                FreeDevice(wake);
                wake = null;
                wakeDown = false;
            }
            if (wake == null && id.Length > 0 && wakeButton > 0)
            {
                foreach (IntPtr handle in HidDevices())
                {
                    if (DeviceId(handle) != id) continue;
                    wake = OpenDevice(handle);
                    break;
                }
            }
            wakePresent = wake != null && wakeButton > 0;
            if (wasPresent != wakePresent) Raise();
        }

        /// <summary>Every report while registered. No allocations unless picking.</summary>
        private void OnInput(IntPtr rawInput)
        {
            uint size = BufferSize;
            uint read = GetRawInputData(rawInput, RID_INPUT, buffer, ref size, headerSize);
            if (read == uint.MaxValue || read < headerSize + 8) return;
            if ((uint)Marshal.ReadInt32(buffer, 0) != RIM_TYPEHID) return;
            IntPtr handle = Marshal.ReadIntPtr(buffer, 8);

            if (isPicking)
            {
                OnPickInput(handle);
                return;
            }
            var w = wake;
            if (w == null || handle != w.Handle || w.Preparsed == IntPtr.Zero) return;
            int button = wakeButton;
            int sizeHid = Marshal.ReadInt32(buffer, (int)headerSize);
            int count = Marshal.ReadInt32(buffer, (int)headerSize + 4);
            for (int r = 0; r < count; r++)
            {
                IntPtr report = new IntPtr(buffer.ToInt64() + headerSize + 8 + r * sizeHid);
                uint length = MaxUsages;
                // Reports without the buttons (another report id) answer otherwise: skipped.
                if (HidP_GetUsages(0, UsagePageButton, 0, usages, ref length, w.Preparsed, report, (uint)sizeHid) != HIDP_STATUS_SUCCESS)
                {
                    continue;
                }
                bool down = false;
                for (int i = 0; i < length; i++)
                {
                    if (usages[i] == button) down = true;
                }
                if (down && !wakeDown)
                {
                    var handler = WakePressed;
                    if (handler != null) handler();
                }
                wakeDown = down;
            }
        }

        private void OnPickInput(IntPtr handle)
        {
            Device device;
            if (!picking.TryGetValue(handle, out device))
            {
                device = OpenDevice(handle);
                picking[handle] = device;
            }
            if (device.Preparsed == IntPtr.Zero || device.Id.Length == 0) return;
            int sizeHid = Marshal.ReadInt32(buffer, (int)headerSize);
            int count = Marshal.ReadInt32(buffer, (int)headerSize + 4);
            for (int r = 0; r < count; r++)
            {
                IntPtr report = new IntPtr(buffer.ToInt64() + headerSize + 8 + r * sizeHid);
                uint length = MaxUsages;
                if (HidP_GetUsages(0, UsagePageButton, 0, usages, ref length, device.Preparsed, report, (uint)sizeHid) != HIDP_STATUS_SUCCESS)
                {
                    continue;
                }
                var down = new HashSet<int>();
                for (int i = 0; i < length; i++) down.Add(usages[i]);
                // The first report only says what was already held: a new press is a button
                // that comes down after it.
                if (device.Down != null)
                {
                    foreach (int button in down)
                    {
                        if (device.Down.Contains(button)) continue;
                        string id = device.Id;
                        string name = ProductName(handle);
                        StopPick();
                        var handler = Picked;
                        if (handler != null) handler(id, name, button);
                        return;
                    }
                }
                device.Down = down;
            }
        }

        private Device OpenDevice(IntPtr handle)
        {
            var device = new Device();
            device.Handle = handle;
            device.Id = DeviceId(handle);
            uint size = 0;
            GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size > 0 && size < 1024 * 1024)
            {
                device.Preparsed = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, device.Preparsed, ref size) == uint.MaxValue)
                {
                    Marshal.FreeHGlobal(device.Preparsed);
                    device.Preparsed = IntPtr.Zero;
                }
            }
            return device;
        }

        private static void FreeDevice(Device device)
        {
            if (device.Preparsed != IntPtr.Zero) Marshal.FreeHGlobal(device.Preparsed);
            device.Preparsed = IntPtr.Zero;
        }

        private void FreePicking()
        {
            foreach (var device in picking.Values) FreeDevice(device);
            picking.Clear();
        }

        private void FreeDevices()
        {
            FreePicking();
            if (wake != null) FreeDevice(wake);
            wake = null;
        }

        private static List<IntPtr> HidDevices()
        {
            var handles = new List<IntPtr>();
            uint count = 0;
            uint itemSize = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
            GetRawInputDeviceList(null, ref count, itemSize);
            if (count == 0) return handles;
            var list = new RAWINPUTDEVICELIST[count + 8];
            count = (uint)list.Length;
            uint n = GetRawInputDeviceList(list, ref count, itemSize);
            if (n == uint.MaxValue) return handles;
            for (int i = 0; i < n; i++)
            {
                if (list[i].Type == RIM_TYPEHID) handles.Add(list[i].Device);
            }
            return handles;
        }

        private static bool Connected(IntPtr handle)
        {
            return HidDevices().Contains(handle);
        }

        private static string DeviceName(IntPtr handle)
        {
            uint size = 0;
            GetRawInputDeviceName(handle, RIDI_DEVICENAME, null, ref size);
            if (size == 0 || size > 4096) return "";
            var name = new StringBuilder((int)size + 1);
            return GetRawInputDeviceName(handle, RIDI_DEVICENAME, name, ref size) == uint.MaxValue ? "" : name.ToString();
        }

        /// <summary>
        /// Which controller it is, the same after a restart: the hardware part of its device path
        /// (\\?\HID#VID_044F&amp;PID_B10A#… → VID_044F&amp;PID_B10A).
        /// </summary>
        public static string IdFromPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int start = path.IndexOf('#');
            if (start < 0) return "";
            int end = path.IndexOf('#', start + 1);
            if (end < 0) return "";
            return path.Substring(start + 1, end - start - 1).ToUpperInvariant();
        }

        private static string DeviceId(IntPtr handle)
        {
            return IdFromPath(DeviceName(handle));
        }

        /// <summary>The controller's own name (its USB product string), or its id.</summary>
        private static string ProductName(IntPtr handle)
        {
            string path = DeviceName(handle);
            try
            {
                IntPtr file = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (file != new IntPtr(-1))
                {
                    try
                    {
                        var text = new byte[256];
                        if (HidD_GetProductString(file, text, (uint)text.Length))
                        {
                            string name = Encoding.Unicode.GetString(text).TrimEnd('\0').Trim();
                            int zero = name.IndexOf('\0');
                            if (zero >= 0) name = name.Substring(0, zero);
                            if (name.Length > 0) return name;
                        }
                    }
                    finally
                    {
                        Native.CloseHandle(file);
                    }
                }
            }
            catch
            {
                // Its id then.
            }
            return IdFromPath(path);
        }

        private void Raise()
        {
            var handler = Changed;
            if (handler != null) handler();
        }

        public void Dispose()
        {
            var w = window;
            if (w != null && w.Handle != IntPtr.Zero) PostMessage(w.Handle, (int)Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (thread != null) thread.Join(2000);
            Marshal.FreeHGlobal(buffer);
        }
    }
}
