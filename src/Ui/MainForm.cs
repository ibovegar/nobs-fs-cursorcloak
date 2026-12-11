// The settings window: state, the circle diagram, the deadzone radius and calibration, the
// options, and whether Nobs SimTools is connected. Closing it hides it: the filter keeps
// running in the tray. It refreshes at 30 Hz only while shown, and not at all when hidden or
// minimised.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NobsCursorCloak.Ui
{
    internal sealed class MainForm : Form
    {
        private readonly SettingsStore store;
        private readonly FilterHost host;
        private readonly ApiServer api;
        private readonly string version;
        private readonly Timer refresh = new Timer();
        private bool exiting;
        private bool applying;

        private readonly Panel content = new Panel();
        private readonly Pill statePill = new Pill();
        private readonly Label stateText = new Label();
        private readonly DeadzoneView diagram = new DeadzoneView();
        private readonly Label diagramHint = new Label();
        private readonly StepperRow radius = new StepperRow();
        private readonly SoftButton calibrate = new SoftButton();
        private readonly Label calibrationText = new Label();
        private readonly SwitchRow enabled = new SwitchRow();
        private readonly SwitchRow simOnly = new SwitchRow();
        private readonly SwitchRow buttonHeld = new SwitchRow();
        private readonly StepperRow hideAfter = new StepperRow();
        private readonly StepperRow recentre = new StepperRow();
        private readonly SwitchRow startWithWindows = new SwitchRow();
        private readonly Pill simTools = new Pill();
        private readonly Label counts = new Label();

        private string lastStateKey;

        public MainForm(SettingsStore store, FilterHost host, ApiServer api, string version)
        {
            this.store = store;
            this.host = host;
            this.api = api;
            this.version = version;

            Text = AppPaths.ProductName;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            ClientSize = new Size(460, 940);
            MinimumSize = new Size(420, 480);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildLayout();
            Wire();
            ShowSettings(store.Current);
            store.Changed += s => { if (IsHandleCreated) BeginInvoke(new Action(() => ShowSettings(s))); };

            refresh.Interval = 33;
            refresh.Tick += (s, e) => Tick();
        }

        private void BuildLayout()
        {
            content.Dock = DockStyle.Fill;
            content.AutoScroll = true;
            content.BackColor = Theme.Card;
            content.Padding = new Padding(20, 14, 20, 18);
            Controls.Add(content);

            int y = 14;
            int w = 420;
            var title = MakeLabel(AppPaths.ProductName, Theme.Title, Theme.Text);
            Place(title, ref y, w - 130, 30, false);
            statePill.SetBounds(20 + w - 130, 14, 130, 30);
            statePill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            content.Controls.Add(statePill);
            y += 2;

            stateText.ForeColor = Theme.TextMid;
            stateText.Font = Theme.Small;
            Place(stateText, ref y, w, 36, true);

            Place(diagram, ref y, w, 360, true);
            diagramHint.Text = "Drag the pink ring or turn the mouse wheel over it. Grey dots: movement held back. " +
                               "Pink: the cursor moved. Dashed: the vibration peak; keep the ring just outside it.";
            diagramHint.ForeColor = Theme.TextDim;
            diagramHint.Font = Theme.Small;
            Place(diagramHint, ref y, w, 52, true);

            radius.Text = "Deadzone radius";
            radius.Hint = "Movement inside the ring is filtered out.";
            radius.Minimum = Limits.RadiusMin;
            radius.Maximum = Limits.RadiusMax;
            radius.Unit = "px";
            Place(radius, ref y, w, 48, true);

            calibrate.Text = "Calibrate (5 s, hands off the mouse)";
            Place(calibrate, ref y, w, 40, true);
            calibrationText.ForeColor = Theme.TextMid;
            calibrationText.Font = Theme.Small;
            Place(calibrationText, ref y, w, 22, true);

            y += 6;
            Place(Separator(), ref y, w, 1, true);
            y += 6;

            enabled.Text = "Filter on";
            enabled.Hint = "Off: the mouse is never touched.";
            Place(enabled, ref y, w, 46, true);
            simOnly.Text = "Only while MSFS is in front";
            simOnly.Hint = "Elsewhere the mouse is untouched (this window excepted, for tuning).";
            Place(simOnly, ref y, w, 46, true);
            buttonHeld.Text = "Let everything through while a button is held";
            buttonHeld.Hint = "For dragging knobs, levers and the camera.";
            Place(buttonHeld, ref y, w, 46, true);

            hideAfter.Text = "Hold again after";
            hideAfter.Hint = "How long the cursor follows after you stop moving.";
            hideAfter.Minimum = Limits.HideAfterMin;
            hideAfter.Maximum = Limits.HideAfterMax;
            hideAfter.Step = 100;
            hideAfter.Unit = "ms";
            Place(hideAfter, ref y, w, 48, true);
            recentre.Text = "Re-centre time";
            recentre.Hint = "How fast the ring catches up with a slow drift.";
            recentre.Minimum = Limits.RecentreMin;
            recentre.Maximum = Limits.RecentreMax;
            recentre.Step = 50;
            recentre.Unit = "ms";
            Place(recentre, ref y, w, 48, true);

            startWithWindows.Text = "Start with Windows";
            startWithWindows.Hint = "Starts in the tray, ready before you fly.";
            Place(startWithWindows, ref y, w, 46, true);

            y += 6;
            Place(Separator(), ref y, w, 1, true);
            y += 8;
            simTools.Text = "SimTools";
            Place(simTools, ref y, 200, 28, false);
            simTools.Left = 20;
            counts.ForeColor = Theme.TextDim;
            counts.Font = Theme.Small;
            counts.TextAlign = ContentAlignment.MiddleRight;
            counts.SetBounds(220, simTools.Top, w - 200, 28);
            counts.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            content.Controls.Add(counts);
            y += 4;
            var versionLabel = MakeLabel("Version " + version + (api.StartError != null ? "  ·  " + api.StartError : ""),
                Theme.Small, api.StartError != null ? Theme.Danger : Theme.TextDim);
            Place(versionLabel, ref y, w, 34, true);
        }

        private Label MakeLabel(string text, Font font, Color colour)
        {
            var label = new Label();
            label.Text = text;
            label.Font = font;
            label.ForeColor = colour;
            label.BackColor = Color.Transparent;
            return label;
        }

        private Control Separator()
        {
            var line = new Panel();
            line.BackColor = Theme.Hairline;
            return line;
        }

        private void Place(Control control, ref int y, int width, int height, bool stretch)
        {
            control.SetBounds(20, y, width, height);
            control.Anchor = AnchorStyles.Top | AnchorStyles.Left | (stretch ? AnchorStyles.Right : 0);
            content.Controls.Add(control);
            y += height + 6;
        }

        private void Wire()
        {
            diagram.RadiusChanging += r => { radius.Value = r; };
            diagram.RadiusCommitted += r => store.Update(s => s.RadiusPx = r);
            radius.ValueChanged += (s, e) => Save(x => x.RadiusPx = radius.Value);
            hideAfter.ValueChanged += (s, e) => Save(x => x.HideAfterMs = hideAfter.Value);
            recentre.ValueChanged += (s, e) => Save(x => x.RecentreMs = recentre.Value);
            enabled.CheckedChanged += (s, e) => Save(x => x.Enabled = enabled.Checked);
            simOnly.CheckedChanged += (s, e) => Save(x => x.SimOnly = simOnly.Checked);
            buttonHeld.CheckedChanged += (s, e) => Save(x => x.PassWhileButtonHeld = buttonHeld.Checked);
            startWithWindows.CheckedChanged += (s, e) => Save(x => x.StartWithWindows = startWithWindows.Checked);
            calibrate.Click += (s, e) => host.Calibrate();
        }

        private void Save(Action<Settings> change)
        {
            if (applying) return;
            store.Update(change);
        }

        private void ShowSettings(Settings s)
        {
            applying = true;
            diagram.RadiusPx = s.RadiusPx;
            radius.Value = s.RadiusPx;
            hideAfter.Value = s.HideAfterMs;
            recentre.Value = s.RecentreMs;
            enabled.Checked = s.Enabled;
            simOnly.Checked = s.SimOnly;
            buttonHeld.Checked = s.PassWhileButtonHeld;
            startWithWindows.Checked = s.StartWithWindows;
            applying = false;
        }

        private void Tick()
        {
            var status = host.Status();
            diagram.SetMotion(host.Trail(700, 400), status.VibrationPx);

            string key = status.State + "|" + status.Tuning + "|" + status.Calibrating + "|" +
                         (status.CalibrationRemainingMs / 1000) + "|" + status.CalibrationResult + "|" + api.ClientConnected;
            if (key == lastStateKey)
            {
                counts.Text = Counts(status);
                return;
            }
            lastStateKey = key;

            statePill.Text = StateLabel(status.State);
            statePill.Tone = Theme.StateColor(status.State);
            stateText.Text = StateDescription(status);
            calibrate.Enabled = !status.Calibrating;
            calibrate.Text = status.Calibrating
                ? "Measuring… " + Math.Max(1, (status.CalibrationRemainingMs + 999) / 1000) + " s, hands off"
                : "Calibrate (5 s, hands off the mouse)";
            calibrationText.Text = status.CalibrationResult ?? "";
            simTools.Text = api.ClientConnected ? "SimTools connected" : "SimTools not open";
            simTools.Tone = api.ClientConnected ? Theme.Success : Theme.TextDim;
            counts.Text = Counts(status);
        }

        private static string Counts(FilterStatus status)
        {
            return "Held back " + status.Blocked.ToString("N0") + "  ·  passed " + status.Passed.ToString("N0");
        }

        private static string StateLabel(string state)
        {
            switch (state)
            {
                case "holding": return "Holding";
                case "following": return "Following";
                case "paused": return "Waiting";
                default: return "Off";
            }
        }

        private static string StateDescription(FilterStatus status)
        {
            string text;
            switch (status.State)
            {
                case "holding": text = "Holding the cursor still: movement stays inside the ring."; break;
                case "following": text = "Following the mouse: it moved past the ring."; break;
                case "paused": text = "Waiting for MSFS: the filter works while the sim is the window in front."; break;
                default: text = "The filter is off: the mouse is never touched."; break;
            }
            if (status.Tuning) text += " Filtering in this window too, so you can tune it here.";
            return text;
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            // A dark title bar (Windows 10 20H1 and later; ignored before).
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
            base.OnHandleCreated(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            UpdateRefresh();
            base.OnVisibleChanged(e);
        }

        protected override void OnResize(EventArgs e)
        {
            UpdateRefresh();
            base.OnResize(e);
        }

        private void UpdateRefresh()
        {
            bool shown = Visible && WindowState != FormWindowState.Minimized;
            if (shown && !refresh.Enabled)
            {
                lastStateKey = null;
                Tick();
            }
            refresh.Enabled = shown;
        }

        /// <summary>
        /// Development: renders the window off-screen to a PNG, with a made-up trail (a shake
        /// inside the ring, then a flick out of it), to check the look without a mouse.
        /// </summary>
        public void Snapshot(string path)
        {
            lastStateKey = null;
            Tick();
            var trail = new List<TrailPoint>();
            var random = new Random(3);
            for (int i = 0; i < 30; i++)
            {
                var p = new TrailPoint();
                p.X = (float)(random.NextDouble() * 10 - 5);
                p.Y = (float)(random.NextDouble() * 6 - 3);
                p.AgeMs = 700 - i * 18;
                trail.Add(p);
            }
            for (int i = 0; i < 8; i++)
            {
                var p = new TrailPoint();
                p.X = 6 + i * 3.5f;
                p.Y = -2 - i * 2.2f;
                p.Passed = 6 + i * 3.5f > 10;
                p.AgeMs = 160 - i * 20;
                trail.Add(p);
            }
            diagram.SetMotion(trail, 6.4);
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Bring the window up (from the tray, or a second start).</summary>
        public void Reveal()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public void ExitApp()
        {
            exiting = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            refresh.Stop();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) refresh.Dispose();
            base.Dispose(disposing);
        }
    }
}
