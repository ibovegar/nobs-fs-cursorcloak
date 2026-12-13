// Nobs CursorCloak: holds the mouse cursor still against the small movements a motion rig
// shakes into the mouse, so MSFS doesn't wake its cursor in VR. Movement past a deadzone ring
// passes as usual.
//
//   Nobs CursorCloak.exe                 start (in the tray) and show the window
//   Nobs CursorCloak.exe --background    start in the tray only (Start with Windows)
//   Nobs CursorCloak.exe --self-test     run the filter's checks, print them, exit 0 / 1
//
// One copy at a time: starting it again shows the running copy's window.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using NobsCursorCloak.Ui;

namespace NobsCursorCloak
{
    internal static class Program
    {
        private const string MutexName = @"Local\NobsCursorCloak";

        /// <summary>
        /// An icon next to the exe at a size: its own frame for that size, not the exe's 32 px
        /// icon scaled down. icon.ico is the logo (the exe, the shortcuts); mouse.ico the mouse alone,
        /// for the title bar and the taskbar button, and tray.ico the same a little bigger, for the
        /// tray (there the logo's dark tile vanishes on a dark taskbar and left the mouse half as big).
        /// </summary>
        internal static Icon AppIcon(string file, Size size)
        {
            try { return new Icon(Path.Combine(Application.StartupPath, file), size); }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return SystemIcons.Application; }
        }

        /// <summary>
        /// The app's own identity on the taskbar. Without it Windows matches the window to its
        /// Start menu shortcut by the exe's path and shows the shortcut's icon (the logo) on the
        /// taskbar button; with it, the button shows the window's icon (the mouse alone).
        /// </summary>
        private const string AppUserModelId = "Nobs.CursorCloak";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        private const string ShowEventName = @"Local\NobsCursorCloak.Show";

        [STAThread]
        private static int Main(string[] args)
        {
            bool background = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--self-test") return SelfTest.Run();
                if (args[i] == "--filter-trace") return SelfTest.FilterTrace();
                if (args[i] == "--snapshot" && i + 1 < args.Length) return Snapshot(args[i + 1]);
                if (args[i] == "--background") background = true;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!background) SignalRunningCopy();
                    return 0;
                }

                SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Log.Line("Start " + BuildInfo.Version);

                var store = new SettingsStore(AppPaths.SettingsFile);
                store.Changed += s =>
                {
                    if (s.StartWithWindows != Autostart.IsEnabled()) Autostart.Set(s.StartWithWindows, Application.ExecutablePath);
                };

                using (var host = new FilterHost(store))
                using (var api = new ApiServer(host, store, BuildInfo.Version))
                {
                    host.Start();
                    api.Start();
                    using (var context = new TrayContext(store, host, api, !background))
                    {
                        Application.Run(context);
                    }
                }
                Log.Line("Exit");
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        /// <summary>Development: the window rendered to a PNG (no tray, no hook, no API).</summary>
        private static int Snapshot(string path)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var store = new SettingsStore(AppPaths.SettingsFile);
            using (var host = new FilterHost(store))
            using (var api = new ApiServer(host, store, BuildInfo.Version))
            using (var form = new MainForm(store, host, api, BuildInfo.Version))
            {
                // Shown off-screen: child controls are only created (and drawn) in a shown window.
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                form.Snapshot(path);
            }
            return 0;
        }

        private static void SignalRunningCopy()
        {
            try
            {
                using (var show = EventWaitHandle.OpenExisting(ShowEventName)) show.Set();
            }
            catch
            {
                // The running copy is still starting: it shows itself anyway.
            }
        }

        /// <summary>The tray icon and its menu; owns the window.</summary>
        private sealed class TrayContext : ApplicationContext
        {
            private readonly NotifyIcon tray = new NotifyIcon();
            private readonly MainForm form;
            private readonly SettingsStore store;
            private readonly ToolStripMenuItem filterItem;
            private readonly EventWaitHandle showEvent;
            private readonly RegisteredWaitHandle showWait;

            public TrayContext(SettingsStore store, FilterHost host, ApiServer api, bool showWindow)
            {
                this.store = store;
                form = new MainForm(store, host, api, BuildInfo.Version);
                form.CreateControl();
                var handle = form.Handle; // so BeginInvoke works before the window is first shown

                var menu = new ContextMenuStrip();
                menu.Items.Add("Open " + AppPaths.ProductName, null, (s, e) => form.Reveal());
                filterItem = new ToolStripMenuItem("Filter on", null, (s, e) => store.Update(x => x.Enabled = !x.Enabled));
                menu.Items.Add(filterItem);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Exit", null, (s, e) => Exit());
                menu.Opening += (s, e) => filterItem.Checked = store.Current.Enabled;

                tray.Icon = AppIcon("tray.ico", SystemInformation.SmallIconSize);
                tray.Text = AppPaths.ProductName;
                tray.ContextMenuStrip = menu;
                tray.DoubleClick += (s, e) => form.Reveal();
                tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) form.Reveal(); };
                tray.Visible = true;

                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
                    (state, timedOut) => form.BeginInvoke(new Action(form.Reveal)), null, Timeout.Infinite, false);

                if (showWindow) form.Reveal();
                GC.KeepAlive(handle);
            }

            private void Exit()
            {
                tray.Visible = false;
                form.ExitApp();
                ExitThread();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    showWait.Unregister(null);
                    showEvent.Dispose();
                    tray.Dispose();
                    form.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
