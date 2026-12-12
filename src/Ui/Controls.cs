// Small owner-drawn controls in the Nobs look: a soft button, a switch row, a stepper row
// (−/+ around a value, as in SimTools) and a status pill. Drawn only when they change.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NobsCursorCloak.Ui
{
    internal abstract class NobsControl : Control
    {
        protected NobsControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.Body;
        }

        protected static Graphics Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            return g;
        }

        protected float Dpi { get { return DeviceDpi / 96f; } }
    }

    /// <summary>The app's button: a raised dark button with an accent label.</summary>
    internal sealed class SoftButton : NobsControl
    {
        private bool hover;
        private bool pressed;

        public SoftButton()
        {
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = !Enabled ? Theme.Raised : pressed ? Theme.LineMid : hover ? Theme.RaisedHover : Theme.Raised;
            using (var path = Theme.RoundRect(r, 6 * Dpi))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(Theme.LineMid))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Theme.Section, ClientRectangle, Enabled ? Theme.Accent : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>A label (and a quieter hint under it) with a switch at the right; click anywhere toggles.</summary>
    internal sealed class SwitchRow : NobsControl
    {
        private bool isChecked;
        public string Hint;
        public event EventHandler CheckedChanged;

        public SwitchRow()
        {
            Cursor = Cursors.Hand;
        }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
            }
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            var handler = CheckedChanged;
            if (handler != null) handler(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            float s = Dpi;
            float trackW = 40 * s, trackH = 22 * s;
            var track = new RectangleF(Width - trackW - 1, (Height - trackH) / 2, trackW, trackH);
            using (var path = Theme.RoundRect(track, trackH / 2))
            using (var brush = new SolidBrush(isChecked ? Theme.AccentMain : Theme.BgDarker))
            using (var pen = new Pen(isChecked ? Theme.AccentMain : Theme.LineMid))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            float knob = trackH - 6 * s;
            float kx = isChecked ? track.Right - knob - 3 * s : track.Left + 3 * s;
            using (var brush = new SolidBrush(isChecked ? Color.White : Theme.TextMid))
            {
                g.FillEllipse(brush, kx, track.Top + 3 * s, knob, knob);
            }

            int textW = (int)(Width - trackW - 12 * s);
            bool hasHint = !string.IsNullOrEmpty(Hint);
            int labelH = TextRenderer.MeasureText(Text, Theme.Body).Height;
            int hintH = hasHint ? TextRenderer.MeasureText(g, Hint, Theme.Small, new Size(textW, 1000), TextFormatFlags.WordBreak).Height : 0;
            int top = (Height - labelH - hintH) / 2;
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, top, textW, labelH), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (hasHint)
            {
                TextRenderer.DrawText(g, Hint, Theme.Small, new Rectangle(0, top + labelH, textW, hintH), Theme.TextDim,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak);
            }
        }
    }

    /// <summary>A label at the left, then − [value] + at the right. No typing.</summary>
    internal sealed class StepperRow : NobsControl
    {
        private int value;
        public int Minimum;
        public int Maximum = 100;
        public int Step = 1;
        public string Unit = "";
        public string Hint;
        public event EventHandler ValueChanged;

        private RectangleF minusRect, plusRect;
        private int hot; // -1 minus, 1 plus
        private readonly Timer repeat = new Timer();
        private int repeatDirection;

        public StepperRow()
        {
            repeat.Tick += (s, e) =>
            {
                repeat.Interval = 70;
                Nudge(repeatDirection);
            };
        }

        public int Value
        {
            get { return value; }
            set
            {
                int clamped = Math.Max(Minimum, Math.Min(Maximum, value));
                if (this.value == clamped) return;
                this.value = clamped;
                Invalidate();
            }
        }

        private void Nudge(int direction)
        {
            int before = value;
            Value = value + direction * Step;
            if (value != before)
            {
                var handler = ValueChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int direction = minusRect.Contains(e.Location) ? -1 : plusRect.Contains(e.Location) ? 1 : 0;
            if (direction != 0)
            {
                repeatDirection = direction;
                Nudge(direction);
                repeat.Interval = 400;
                repeat.Start();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            repeat.Stop();
            base.OnMouseUp(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next = minusRect.Contains(e.Location) ? -1 : plusRect.Contains(e.Location) ? 1 : 0;
            Cursor = next != 0 ? Cursors.Hand : Cursors.Default;
            if (next != hot)
            {
                hot = next;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = 0;
            repeat.Stop();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) repeat.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            float s = Dpi;
            float h = Math.Min(Height - 2, 36 * s);
            float button = h;
            float valueW = 92 * s;
            float right = Width - 1;
            float top = (Height - h) / 2;
            plusRect = new RectangleF(right - button, top, button, h);
            var valueRect = new RectangleF(plusRect.Left - valueW, top, valueW, h);
            minusRect = new RectangleF(valueRect.Left - button, top, button, h);

            var box = new RectangleF(minusRect.Left, top, plusRect.Right - minusRect.Left, h);
            using (var path = Theme.RoundRect(box, 6 * s))
            using (var brush = new SolidBrush(Theme.BgDarker))
            using (var pen = new Pen(Theme.LineMid))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            DrawSign(g, minusRect, "−", hot == -1, value > Minimum);
            DrawSign(g, plusRect, "+", hot == 1, value < Maximum);

            string text = value + (Unit.Length > 0 ? " " + Unit : "");
            TextRenderer.DrawText(g, text, Theme.Value, Rectangle.Round(valueRect), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int textW = (int)(minusRect.Left - 10 * s);
            bool hasHint = !string.IsNullOrEmpty(Hint);
            int labelH = TextRenderer.MeasureText(Text, Theme.Body).Height;
            int hintH = hasHint ? TextRenderer.MeasureText(g, Hint, Theme.Small, new Size(textW, 1000), TextFormatFlags.WordBreak).Height : 0;
            int y = (Height - labelH - hintH) / 2;
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, y, textW, labelH), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (hasHint)
            {
                TextRenderer.DrawText(g, Hint, Theme.Small, new Rectangle(0, y + labelH, textW, hintH), Theme.TextDim,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak);
            }
        }

        private void DrawSign(Graphics g, RectangleF r, string sign, bool isHot, bool enabled)
        {
            var inner = RectangleF.Inflate(r, -3 * Dpi, -3 * Dpi);
            using (var path = Theme.RoundRect(inner, 5 * Dpi))
            using (var brush = new SolidBrush(isHot && enabled ? Theme.RaisedHover : Theme.Raised))
            {
                g.FillPath(brush, path);
            }
            TextRenderer.DrawText(g, sign, Theme.Title, Rectangle.Round(r), enabled ? Theme.Accent : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>A label, then a row of segments under it: pick one (as SimTools' SegmentedControl).</summary>
    internal sealed class ChoiceRow : NobsControl
    {
        private string[] values = new string[0];
        private string[] labels = new string[0];
        private string selected = "";
        private int hot = -1;
        private RectangleF[] segments = new RectangleF[0];
        public event EventHandler SelectedChanged;

        public void SetOptions(string[] optionValues, string[] optionLabels)
        {
            values = optionValues;
            labels = optionLabels;
            Invalidate();
        }

        public string Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                Invalidate();
            }
        }

        private int At(Point p)
        {
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next = At(e.Location);
            Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
            if (next != hot)
            {
                hot = next;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int i = At(e.Location);
            if (i >= 0 && values[i] != selected)
            {
                Selected = values[i];
                var handler = SelectedChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            float s = Dpi;
            int labelH = TextRenderer.MeasureText(Text, Theme.Body).Height;
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, 0, Width, labelH), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

            float top = labelH + 6 * s;
            float h = Math.Min(Height - top - 1, 34 * s);
            var box = new RectangleF(0.5f, top, Width - 1.5f, h);
            using (var path = Theme.RoundRect(box, 6 * s))
            using (var brush = new SolidBrush(Theme.BgDarker))
            using (var pen = new Pen(Theme.LineMid))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            int n = values.Length;
            segments = new RectangleF[n];
            if (n == 0) return;
            float w = box.Width / n;
            for (int i = 0; i < n; i++)
            {
                var r = new RectangleF(box.Left + i * w, top, w, h);
                segments[i] = r;
                bool active = values[i] == selected;
                if (active || hot == i)
                {
                    var inner = RectangleF.Inflate(r, -3 * s, -3 * s);
                    using (var path = Theme.RoundRect(inner, 5 * s))
                    using (var brush = new SolidBrush(active ? Theme.Alpha(Theme.AccentMain, 0.22) : Theme.Raised))
                    {
                        g.FillPath(brush, path);
                        if (active)
                        {
                            using (var pen = new Pen(Theme.Alpha(Theme.Accent, 0.6))) g.DrawPath(pen, path);
                        }
                    }
                }
                TextRenderer.DrawText(g, labels[i], Theme.Section, Rectangle.Round(r), active ? Theme.Accent : Theme.TextMid,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }

    /// <summary>A label and a hint (its state) at the left, a button at the right.</summary>
    internal sealed class ActionRow : NobsControl
    {
        private string hint = "";
        private string buttonText = "";
        private bool buttonEnabled = true;
        private Color hintColor = Theme.TextDim;
        private bool hover;
        private bool pressed;
        private RectangleF buttonRect;
        public event EventHandler ButtonClick;

        public string Hint
        {
            get { return hint; }
            set { if (hint != value) { hint = value ?? ""; Invalidate(); } }
        }

        public Color HintColor
        {
            get { return hintColor; }
            set { if (hintColor != value) { hintColor = value; Invalidate(); } }
        }

        /// <summary>The button's label; empty hides the button.</summary>
        public string ButtonText
        {
            get { return buttonText; }
            set { if (buttonText != value) { buttonText = value ?? ""; Invalidate(); } }
        }

        public bool ButtonEnabled
        {
            get { return buttonEnabled; }
            set { if (buttonEnabled != value) { buttonEnabled = value; Invalidate(); } }
        }

        private bool OnButton(Point p)
        {
            return buttonText.Length > 0 && buttonRect.Contains(p);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool next = OnButton(e.Location);
            Cursor = next && buttonEnabled ? Cursors.Hand : Cursors.Default;
            if (next != hover)
            {
                hover = next;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (OnButton(e.Location) && buttonEnabled)
            {
                pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool click = pressed && OnButton(e.Location) && buttonEnabled;
            pressed = false;
            Invalidate();
            if (click)
            {
                var handler = ButtonClick;
                if (handler != null) handler(this, EventArgs.Empty);
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            float s = Dpi;
            float textRight = Width;
            if (buttonText.Length > 0)
            {
                float bw = TextRenderer.MeasureText(buttonText, Theme.Section).Width + 28 * s;
                float bh = Math.Min(Height - 2, 34 * s);
                buttonRect = new RectangleF(Width - bw - 1, (Height - bh) / 2, bw, bh);
                Color fill = !buttonEnabled ? Theme.Raised : pressed ? Theme.LineMid : hover ? Theme.RaisedHover : Theme.Raised;
                using (var path = Theme.RoundRect(buttonRect, 6 * s))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(Theme.LineMid))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, buttonText, Theme.Section, Rectangle.Round(buttonRect),
                    buttonEnabled ? Theme.Accent : Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                textRight = buttonRect.Left - 12 * s;
            }

            int textW = (int)Math.Max(10, textRight);
            bool hasHint = hint.Length > 0;
            int labelH = TextRenderer.MeasureText(Text, Theme.Body).Height;
            int hintH = hasHint ? TextRenderer.MeasureText(g, hint, Theme.Small, new Size(textW, 1000), TextFormatFlags.WordBreak).Height : 0;
            int top = (Height - labelH - hintH) / 2;
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, top, textW, labelH), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (hasHint)
            {
                TextRenderer.DrawText(g, hint, Theme.Small, new Rectangle(0, top + labelH, textW, hintH), hintColor,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak);
            }
        }
    }

    /// <summary>A status pill: a coloured dot and a short text.</summary>
    internal sealed class Pill : NobsControl
    {
        private Color tone = Theme.TextDim;
        /// <summary>Draw the pill at the left of its box (else at the right).</summary>
        public bool AlignLeft;

        public Color Tone
        {
            get { return tone; }
            set
            {
                if (tone == value) return;
                tone = value;
                Invalidate();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            float s = Dpi;
            string label = Text.ToUpperInvariant();
            var size = TextRenderer.MeasureText(label, Theme.Label);
            float w = size.Width + 26 * s;
            float h = Math.Min(Height - 1, 24 * s);
            var r = new RectangleF(AlignLeft ? 0.5f : Width - w - 1, (Height - h) / 2, w, h);
            using (var path = Theme.RoundRect(r, h / 2))
            using (var brush = new SolidBrush(Theme.Alpha(tone, 0.14)))
            using (var pen = new Pen(Theme.Alpha(tone, 0.45)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            float dot = 7 * s;
            using (var brush = new SolidBrush(tone))
            {
                g.FillEllipse(brush, r.Left + 9 * s, r.Top + (h - dot) / 2, dot, dot);
            }
            TextRenderer.DrawText(g, label, Theme.Label,
                new Rectangle((int)(r.Left + 20 * s), (int)r.Top, size.Width + 4, (int)h), tone,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>The CursorCloak logo (embedded from installer/assets/icon.png), scaled smoothly to its box.</summary>
    internal sealed class LogoView : NobsControl
    {
        private static Image logo;

        private static Image Logo
        {
            get
            {
                if (logo == null)
                {
                    var stream = typeof(LogoView).Assembly.GetManifestResourceStream("NobsCursorCloak.logo.png");
                    if (stream != null) logo = Image.FromStream(stream);
                }
                return logo;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            var image = Logo;
            if (image == null) return;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int size = Math.Min(Width, Height);
            g.DrawImage(image, new Rectangle((Width - size) / 2, (Height - size) / 2, size, size));
        }
    }
}
