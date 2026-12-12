// Calibrating at the desk: reads the mouse's raw input (the same counts MSFS reads) and feeds
// it to a filter, to measure the rig's vibration. It only reads: the mouse is never held back
// or changed. It runs only during a calibration (5 s), on its own thread with a message-only
// window; nothing is registered otherwise.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace NobsCursorCloak
{
    internal sealed class RawMouse
    {
        private const int WM_INPUT = 0x00FF;
        private const int WM_CLOSE = 0x0010;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIDEV_REMOVE = 0x00000001;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort MOUSE_MOVE_ABSOLUTE = 0x01;
        private const int BufferSize = 256;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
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
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly CloakFilter filter;
        private Reader window;
        private Thread thread;

        public RawMouse(CloakFilter filter)
        {
            this.filter = filter;
        }

        public void Start()
        {
            var ready = new ManualResetEvent(false);
            thread = new Thread(() =>
            {
                window = new Reader(filter);
                var cp = new CreateParams();
                cp.Parent = new IntPtr(-3); // HWND_MESSAGE: a message-only window
                window.CreateHandle(cp);
                window.Register(true);
                ready.Set();
                Application.Run();
            });
            thread.Name = "CursorCloak calibration";
            thread.IsBackground = true;
            thread.Start();
            ready.WaitOne(3000);
        }

        public void Stop()
        {
            var w = window;
            if (w != null && w.Handle != IntPtr.Zero) PostMessage(w.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            if (thread != null) thread.Join(2000);
        }

        private sealed class Reader : NativeWindow
        {
            private readonly CloakFilter filter;
            private readonly uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            private readonly IntPtr buffer = Marshal.AllocHGlobal(BufferSize);

            public Reader(CloakFilter filter)
            {
                this.filter = filter;
            }

            public void Register(bool on)
            {
                var devices = new RAWINPUTDEVICE[1];
                devices[0].UsagePage = 0x01;
                devices[0].Usage = 0x02; // mouse
                devices[0].Flags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE;
                devices[0].Target = on ? Handle : IntPtr.Zero;
                if (!RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
                {
                    Log.Line("Calibration could not read the mouse (error " + Marshal.GetLastWin32Error() + ")");
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_INPUT)
                {
                    Read(m.LParam);
                }
                else if (m.Msg == WM_CLOSE)
                {
                    Register(false);
                    DestroyHandle();
                    Marshal.FreeHGlobal(buffer);
                    Application.ExitThread();
                    return;
                }
                base.WndProc(ref m);
            }

            /// <summary>A physical mouse's relative movement goes to the filter, as in MSFS.</summary>
            private void Read(IntPtr rawInput)
            {
                uint size = BufferSize;
                uint read = GetRawInputData(rawInput, RID_INPUT, buffer, ref size, headerSize);
                if (read == uint.MaxValue || read < headerSize + 20) return;
                if ((uint)Marshal.ReadInt32(buffer, 0) != RIM_TYPEMOUSE) return;
                if (Marshal.ReadIntPtr(buffer, 8) == IntPtr.Zero) return; // made by software
                int data = (int)headerSize;
                ushort flags = (ushort)Marshal.ReadInt16(buffer, data);
                if ((flags & MOUSE_MOVE_ABSOLUTE) != 0) return;
                int dx = Marshal.ReadInt32(buffer, data + 12);
                int dy = Marshal.ReadInt32(buffer, data + 16);
                if (dx == 0 && dy == 0) return;
                filter.OnMove(Environment.TickCount, dx, dy);
            }
        }
    }
}
