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
        private readonly SwitchRow vrLayer = new SwitchRow();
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
        // large as the window allows. Right: the settings, fixed width. The version and SimTools'
        // connection in the bottom-right corner. Sizes are at 96 DPI, scaled by S().
        private const int DefaultWidth = 1100;
        private const int DefaultHeight = 740;
        private const int MinWidth = 800;
        private const int MinHeight = 720;
        private const int Edge = 24;
        /// <summary>The margins at the left and the right, wider than at the top and bottom.</summary>
        private const int SideEdge = 48;
        /// <summary>Between the diagram and the hint under it.</summary>
        private const int HintGap = 18;
        private const int ColumnGap = 40;
        private const int RightWidth = 400;
        private const int HeaderTop = 18;
        private const int HeaderH = 30;
        private const int PillW = 150;
        private const int HintH = 36;
        private const int HeadingH = 24;
        private const int SmallestDiagram = 260;

        /// <summary>One row of the settings column: its height and the space above it.</summary>
        private sealed class Row
        {
            public Control Control;
            public int Height;
            public int SpaceBefore;
        }

        private readonly List<Row> settingsColumn = new List<Row>();
        private readonly Label diagramTitle = new Label();
        private readonly Label versionLabel = new Label();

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

            // The header: what the filter does now, as a pill and a line beside it.
            statePill.AlignLeft = true;
            content.Controls.Add(statePill);
            stateText.ForeColor = Theme.TextMid;
            stateText.Font = Theme.Body;
            stateText.TextAlign = ContentAlignment.MiddleLeft;
            content.Controls.Add(stateText);

            diagramTitle.Text = "Mouse movement";
            diagramTitle.Font = Theme.Section;
            diagramTitle.ForeColor = Theme.Text;
            diagramTitle.BackColor = Color.Transparent;
            content.Controls.Add(diagramTitle);
            content.Controls.Add(diagram);
            diagramHint.Text = "Drag the pink ring or turn the mouse wheel over it. Grey dots: movement held back. " +
                               "Pink: the cursor moved. Dashed: the vibration peak; keep the ring just outside it.";
            diagramHint.ForeColor = Theme.TextDim;
            diagramHint.Font = Theme.Small;
            diagramHint.TextAlign = ContentAlignment.TopCenter;
            content.Controls.Add(diagramHint);

            radius.Text = "Radius";
            radius.Hint = "Movement inside the ring is filtered out.";
            radius.Minimum = Limits.RadiusMin;
            radius.Maximum = Limits.RadiusMax;
            radius.Unit = "px";
            AddRow(MakeLabel("Deadzone", Theme.Section, Theme.Text), HeadingH, 0);
            AddRow(radius, 52, 6);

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
            vrLayer.Text = "Filter inside MSFS (VR)";
            vrLayer.Hint = LayerHint("waiting");
            AddRow(vrLayer, 52, 6);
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
            counts.ForeColor = Theme.TextDim;
            counts.Font = Theme.Small;
            counts.TextAlign = ContentAlignment.MiddleRight;
            AddRow(counts, 22, 10);

            AddRow(Separator(), 1, 10);
            startWithWindows.Text = "Start with Windows";
            startWithWindows.Hint = "Starts in the tray, ready before you fly.";
            AddRow(startWithWindows, 46, 10);

            // The bottom-right corner, on one line: SimTools' connection, then the version.
            simTools.Text = "SimTools";
            content.Controls.Add(simTools);
            versionLabel.Text = "Version " + version + (api.StartError != null ? "  ·  " + api.StartError : "");
            versionLabel.Font = Theme.Small;
            versionLabel.ForeColor = api.StartError != null ? Theme.Danger : Theme.TextDim;
            versionLabel.TextAlign = ContentAlignment.MiddleRight;
            content.Controls.Add(versionLabel);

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
            if (settingsColumn.Count == 0) return;
            int w = content.ClientSize.Width;
            int h = content.ClientSize.Height;
            int edge = S(Edge);
            int left = S(SideEdge);

            PlaceHeader();
            int top = S(HeaderTop + HeaderH + 18);

            // The bottom-right corner: the version at the right, SimTools' pill before it.
            int footerH = S(28);
            int footerY = h - edge - footerH;
            int versionW = TextRenderer.MeasureText(versionLabel.Text, versionLabel.Font).Width + S(4);
            int footerRight = w - S(SideEdge);
            versionLabel.SetBounds(footerRight - versionW, footerY, versionW, footerH);
            int pillW = S(220);
            simTools.SetBounds(footerRight - versionW - S(14) - pillW, footerY, pillW, footerH);

            // The settings column, at the right.
            int rightW = S(RightWidth);
            int rightX = w - S(SideEdge) - rightW;
            PlaceColumn(settingsColumn, rightX, top, rightW);

            // The diagram, as large as the space at the left allows, centred in it.
            // Its heading on the same line as the columns' headings.
            int leftW = rightX - S(ColumnGap) - left;
            diagramTitle.SetBounds(left, top, leftW, S(HeadingH));
            int diagramTop = top + S(HeadingH + 8);
            int availableH = h - diagramTop - S(HintGap + HintH) - edge;
            int size = Math.Max(S(SmallestDiagram), Math.Min(leftW, availableH));
            int x = left + Math.Max(0, (leftW - size) / 2);
            diagram.SetBounds(x, diagramTop, size, size);
            diagramHint.SetBounds(x, diagramTop + size + S(HintGap), size, S(HintH));
        }

        /// <summary>One line across the top: the state pill (as wide as its text), then what it means.</summary>
        private void PlaceHeader()
        {
            int left = S(SideEdge);
            int pillW = Math.Min(S(PillW), TextRenderer.MeasureText(statePill.Text.ToUpperInvariant(), Theme.Label).Width + S(28));
            statePill.SetBounds(left, S(HeaderTop), pillW, S(HeaderH));
            int textX = left + pillW + S(12);
            stateText.SetBounds(textX, S(HeaderTop), Math.Max(0, content.ClientSize.Width - S(SideEdge) - textX), S(HeaderH));
        }

        private void PlaceColumn(List<Row> column, int x, int top, int width)
        {
            int y = top;
            foreach (var row in column)
            {
                y += S(row.SpaceBefore);
                row.Control.SetBounds(x, y, width, S(row.Height));
                y += S(row.Height);
            }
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
            vrLayer.CheckedChanged += (s, e) => Save(x => x.VrLayer = vrLayer.Checked);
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
            vrLayer.Checked = s.VrLayer;
            buttonHeld.Checked = s.PassWhileButtonHeld;
            startWithWindows.Checked = s.StartWithWindows;
            applying = false;
            lastStateKey = null;
        }

        private void Tick()
        {
            var status = host.Status();
            diagram.SetMotion(host.Trail(700, 400), status.VibrationPx);

            string key = status.State + "|" + status.Tuning + "|" + status.Calibrating + "|" +
                         (status.CalibrationRemainingMs / 1000) + "|" + status.CalibrationResult + "|" + api.ClientConnected +
                         "|" + status.Layer;
            if (key == lastStateKey)
            {
                counts.Text = Counts(status);
                return;
            }
            lastStateKey = key;

            vrLayer.Hint = LayerHint(status.Layer);
            vrLayer.Invalidate();
            statePill.Text = StateLabel(status.State);
            statePill.Tone = Theme.StateColor(status.State);
            stateText.Text = StateDescription(status);
            PlaceHeader();
            calibrate.Enabled = !status.Calibrating;
            calibrate.Text = status.Calibrating
                ? "Measuring… " + Math.Max(1, (status.CalibrationRemainingMs + 999) / 1000) + " s, hands off"
                : "Calibrate (5 s, hands off the mouse)";
            calibrationText.Text = status.CalibrationResult ?? "";
            simTools.Text = api.ClientConnected ? "SimTools connected" : "SimTools not open";
            simTools.Tone = api.ClientConnected ? Theme.Success : Theme.TextDim;
            counts.Text = Counts(status);
        }

        /// <summary>The VR layer's state, under its switch.</summary>
        private static string LayerHint(string layer)
        {
            switch (layer)
            {
                case "filtering": return "Filtering inside MSFS: the sim gets only what passes the ring.";
                case "failed": return "Loaded in MSFS, but it couldn't reach the sim's mouse input (see the log).";
                case "off": return "Off: in VR, MSFS sees every movement.";
                default: return "Starts with MSFS's VR (an OpenXR layer). Restart MSFS after turning it on.";
            }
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
        /// Development: renders the window off-screen to a PNG, to check the look without a mouse.
        /// The trail is the real filter's, fed a made-up motion: a shake inside the ring, then a
        /// flick out of it (the dot then stays on the ring's edge, as in the app).
        /// </summary>
        public void Snapshot(string path)
        {
            lastStateKey = null;
            Tick();
            var filter = new CloakFilter();
            filter.RadiusPx = radius.Value;
            var random = new Random(3);
            int t = 1000, x = 0, y = 0;
            for (int i = 0; i < 520; i++)
            {
                int nx = random.Next(-4, 5), ny = random.Next(-2, 3);
                filter.OnMove(++t, nx - x, ny - y);
                x = nx;
                y = ny;
            }
            for (int i = 0; i < 90; i++) filter.OnMove(t += 2, 2, -1);
            diagram.SetMotion(filter.CopyTrail(t, 700, 400), filter.VibrationPeak(t));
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
