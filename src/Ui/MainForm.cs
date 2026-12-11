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
            // Laid out in code (LayoutContent), scaled by the monitor's DPI there.
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            ClientSize = new Size(S(DefaultWidth), S(DefaultHeight));
            MinimumSize = SizeFromClientSize(new Size(S(MinWidth), S(MinHeight)));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildLayout();
            Wire();
            ShowSettings(store.Current);
            store.Changed += s => { if (IsHandleCreated) BeginInvoke(new Action(() => ShowSettings(s))); };

            refresh.Interval = 33;
            refresh.Tick += (s, e) => Tick();
        }

        // The window: a header across the top, then two columns. Left: the circle diagram, as
        // large as the window allows. Right: a column of settings, fixed width. Sizes are at
        // 96 DPI, scaled by S().
        private const int DefaultWidth = 1000;
        private const int DefaultHeight = 700;
        private const int MinWidth = 780;
        private const int MinHeight = 680;
        private const int Edge = 24;
        private const int ColumnGap = 36;
        private const int RightWidth = 420;
        private const int HeaderTop = 18;
        private const int HeaderH = 30;
        private const int StateH = 22;
        private const int HintH = 36;
        private const int SmallestDiagram = 260;

        /// <summary>One row of the settings column: its height and the space above it.</summary>
        private sealed class Row
        {
            public Control Control;
            public int Height;
            public int SpaceBefore;
        }

        private readonly List<Row> settingsColumn = new List<Row>();
        private Label title;
        private readonly LogoView logo = new LogoView();

        private int S(int value)
        {
            return (int)Math.Round(value * DeviceDpi / 96.0);
        }

        private void BuildLayout()
        {
            content.Dock = DockStyle.Fill;
            content.BackColor = Theme.Card;
            Controls.Add(content);
            content.Resize += (s, e) => LayoutContent();

            content.Controls.Add(logo);
            title = MakeLabel(AppPaths.ProductName, Theme.Title, Theme.Text);
            content.Controls.Add(title);
            content.Controls.Add(statePill);
            stateText.ForeColor = Theme.TextMid;
            stateText.Font = Theme.Small;
            content.Controls.Add(stateText);

            content.Controls.Add(diagram);
            diagramHint.Text = "Drag the pink ring or turn the mouse wheel over it. Grey dots: movement held back. " +
                               "Pink: the cursor moved. Dashed: the vibration peak; keep the ring just outside it.";
            diagramHint.ForeColor = Theme.TextDim;
            diagramHint.Font = Theme.Small;
            diagramHint.TextAlign = ContentAlignment.TopCenter;
            content.Controls.Add(diagramHint);

            radius.Text = "Deadzone radius";
            radius.Hint = "Movement inside the ring is filtered out.";
            radius.Minimum = Limits.RadiusMin;
            radius.Maximum = Limits.RadiusMax;
            radius.Unit = "px";
            AddRow(radius, 52, 0);

            calibrate.Text = "Calibrate (5 s, hands off the mouse)";
            AddRow(calibrate, 40, 8);
            calibrationText.ForeColor = Theme.TextMid;
            calibrationText.Font = Theme.Small;
            AddRow(calibrationText, 22, 4);

            AddRow(Separator(), 1, 10);

            enabled.Text = "Filter on";
            enabled.Hint = "Off: the mouse is never touched.";
            AddRow(enabled, 46, 10);
            simOnly.Text = "Only while MSFS is in front";
            simOnly.Hint = "Elsewhere the mouse is untouched (this window excepted, for tuning).";
            AddRow(simOnly, 46, 4);
            buttonHeld.Text = "Let everything through while a button is held";
            buttonHeld.Hint = "For dragging knobs, levers and the camera.";
            AddRow(buttonHeld, 46, 4);

            hideAfter.Text = "Hold again after";
            hideAfter.Hint = "How long the cursor follows after you stop moving.";
            hideAfter.Minimum = Limits.HideAfterMin;
            hideAfter.Maximum = Limits.HideAfterMax;
            hideAfter.Step = 100;
            hideAfter.Unit = "ms";
            AddRow(hideAfter, 52, 4);
            recentre.Text = "Re-centre time";
            recentre.Hint = "How fast the ring catches up with a slow drift.";
            recentre.Minimum = Limits.RecentreMin;
            recentre.Maximum = Limits.RecentreMax;
            recentre.Step = 50;
            recentre.Unit = "ms";
            AddRow(recentre, 52, 4);

            startWithWindows.Text = "Start with Windows";
            startWithWindows.Hint = "Starts in the tray, ready before you fly.";
            AddRow(startWithWindows, 46, 4);

            AddRow(Separator(), 1, 10);

            // SimTools' connection at the left, the counts at the right, on one line.
            var footer = new Panel();
            footer.BackColor = Theme.Card;
            simTools.Text = "SimTools";
            simTools.Dock = DockStyle.Left;
            simTools.Width = S(230);
            simTools.AlignLeft = true;
            counts.ForeColor = Theme.TextDim;
            counts.Font = Theme.Small;
            counts.TextAlign = ContentAlignment.MiddleRight;
            counts.Dock = DockStyle.Fill;
            footer.Controls.Add(counts);
            footer.Controls.Add(simTools);
            AddRow(footer, 28, 10);

            var versionLabel = MakeLabel("Version " + version + (api.StartError != null ? "  ·  " + api.StartError : ""),
                Theme.Small, api.StartError != null ? Theme.Danger : Theme.TextDim);
            AddRow(versionLabel, 22, 4);

            LayoutContent();
        }

        private void AddRow(Control control, int height, int spaceBefore)
        {
            var row = new Row();
            row.Control = control;
            row.Height = height;
            row.SpaceBefore = spaceBefore;
            settingsColumn.Add(row);
            content.Controls.Add(control);
        }

        /// <summary>Places everything for the current size and DPI.</summary>
        private void LayoutContent()
        {
            if (title == null) return;
            int w = content.ClientSize.Width;
            int h = content.ClientSize.Height;
            int edge = S(Edge);

            // The logo at the left, the title and the state line beside it.
            int logoSize = S(HeaderH + 2 + StateH);
            logo.SetBounds(edge, S(HeaderTop), logoSize, logoSize);
            int textX = edge + logoSize + S(14);
            title.SetBounds(textX, S(HeaderTop), S(420), S(HeaderH));
            statePill.SetBounds(w - edge - S(160), S(HeaderTop), S(160), S(HeaderH));
            stateText.SetBounds(textX, S(HeaderTop + HeaderH + 2), w - edge - textX, S(StateH));
            int top = S(HeaderTop + HeaderH + 2 + StateH + 16);

            // The settings column, at the right.
            int rightW = S(RightWidth);
            int rightX = w - edge - rightW;
            int y = top;
            foreach (var row in settingsColumn)
            {
                y += S(row.SpaceBefore);
                row.Control.SetBounds(rightX, y, rightW, S(row.Height));
                y += S(row.Height);
            }

            // The diagram, as large as the space at the left allows, centred in it.
            int leftW = rightX - S(ColumnGap) - edge;
            int availableH = h - top - S(8 + HintH) - edge;
            int size = Math.Max(S(SmallestDiagram), Math.Min(leftW, availableH));
            int x = edge + Math.Max(0, (leftW - size) / 2);
            diagram.SetBounds(x, top, size, size);
            diagramHint.SetBounds(x, top + size + S(8), size, S(HintH));
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            MinimumSize = SizeFromClientSize(new Size(S(MinWidth), S(MinHeight)));
            LayoutContent();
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
