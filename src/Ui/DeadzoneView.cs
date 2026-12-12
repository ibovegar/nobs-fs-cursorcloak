// The circle diagram: the mouse's movement around the deadzone's centre, drawn to scale.
//
//   - The disc's edge is Limits.DiagramRangePx of mouse movement; faint rings every 10 px.
//   - The deadzone is the pink ring, its radius the setting: drag it (or press anywhere in
//     the disc and drag), or turn the mouse wheel over the disc, to change it.
//   - The dashed amber ring is the vibration peak (the largest shake of the last ~2 s while
//     holding): the deadzone should sit just outside it.
//   - The trail: the last 0.7 s of movement. Grey dots were swallowed (the cursor held
//     still), pink ones passed (the cursor moved). Movement past the edge is drawn on the edge.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NobsCursorCloak.Ui
{
    internal sealed class DeadzoneView : NobsControl
    {
        private int radiusPx = 12;
        /// <summary>The ring in use now (grown in turbulence); drawn when wider than RadiusPx.</summary>
        private int radiusNowPx;
        private double vibrationPx;
        private List<TrailPoint> trail = new List<TrailPoint>();
        private bool dragging;
        private const int TrailMs = 700;

        /// <summary>While dragging or turning the wheel: the radius shown, not yet saved.</summary>
        public event Action<int> RadiusChanging;
        /// <summary>The pilot let go: save this radius.</summary>
        public event Action<int> RadiusCommitted;

        public DeadzoneView()
        {
            Cursor = Cursors.Cross;
            BackColor = Theme.Card;
        }

        public int RadiusPx
        {
            get { return radiusPx; }
            set
            {
                if (dragging || radiusPx == value) return;
                radiusPx = value;
                Invalidate();
            }
        }

        /// <summary>The ring in use now, px (wider than RadiusPx in turbulence).</summary>
        public void SetRadiusNow(int radius)
        {
            if (radiusNowPx == radius) return;
            radiusNowPx = radius;
            Invalidate();
        }

        public void SetMotion(List<TrailPoint> points, double vibration)
        {
            // Nothing to animate (no movement, same peak): skip the repaint.
            if (points.Count == 0 && trail.Count == 0 && Math.Abs(vibration - vibrationPx) < 0.05) return;
            trail = points;
            vibrationPx = vibration;
            Invalidate();
        }

        private float DiscRadius { get { return Math.Min(Width, Height) / 2f - 6 * Dpi; } }
        private float PxScale { get { return DiscRadius / Limits.DiagramRangePx; } }
        private PointF Centre { get { return new PointF(Width / 2f, Height / 2f); } }

        private int RadiusAt(Point p)
        {
            var c = Centre;
            double d = Math.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y)) / PxScale;
            return Math.Max(Limits.RadiusMin, Math.Min(Limits.RadiusMax, (int)Math.Round(d)));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                SetDragRadius(RadiusAt(e.Location));
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) SetDragRadius(RadiusAt(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                var handler = RadiusCommitted;
                if (handler != null) handler(radiusPx);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Focus();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int next = Math.Max(Limits.RadiusMin, Math.Min(Limits.RadiusMax, radiusPx + Math.Sign(e.Delta)));
            if (next != radiusPx)
            {
                radiusPx = next;
                Invalidate();
                var handler = RadiusCommitted;
                if (handler != null) handler(radiusPx);
            }
            base.OnMouseWheel(e);
        }

        private void SetDragRadius(int value)
        {
            if (value == radiusPx) return;
            radiusPx = value;
            Invalidate();
            var handler = RadiusChanging;
            if (handler != null) handler(value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(BackColor);
            float s = Dpi;
            var c = Centre;
            float R = DiscRadius;
            float k = PxScale;
            if (R <= 10) return;

            // The disc, with a soft glow toward its rim (a radial gradient, no blur).
            var disc = new RectangleF(c.X - R, c.Y - R, 2 * R, 2 * R);
            using (var brush = new SolidBrush(Theme.Bg)) g.FillEllipse(brush, disc);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(disc);
                using (var glow = new PathGradientBrush(path))
                {
                    glow.CenterColor = Theme.Alpha(Theme.GlowCard, 0);
                    glow.SurroundColors = new[] { Theme.Alpha(Theme.GlowCard, 0.55) };
                    var blend = new Blend(3);
                    blend.Positions = new[] { 0f, 0.25f, 1f };
                    blend.Factors = new[] { 0f, 0.05f, 1f };
                    glow.Blend = blend;
                    g.FillEllipse(glow, disc);
                }
            }

            // Scale rings every 10 px, labelled at the top.
            using (var pen = new Pen(Theme.Hairline, 1))
            {
                for (int px = 10; px < Limits.DiagramRangePx; px += 10)
                {
                    float r = px * k;
                    g.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);
                    TextRenderer.DrawText(g, px.ToString(), Theme.Mono, new Point((int)(c.X + 3 * s), (int)(c.Y - r - 1)),
                        Theme.TextDim, TextFormatFlags.NoPadding);
                }
                g.DrawLine(pen, c.X - R, c.Y, c.X + R, c.Y);
                g.DrawLine(pen, c.X, c.Y - R, c.X, c.Y + R);
            }
            using (var pen = new Pen(Theme.GlowRim, 1.2f)) g.DrawEllipse(pen, disc);

            // The deadzone: a faint fill and the pink ring, with a handle.
            float zr = radiusPx * k;
            var zone = new RectangleF(c.X - zr, c.Y - zr, 2 * zr, 2 * zr);
            using (var brush = new SolidBrush(Theme.Alpha(Theme.AccentMain, 0.12))) g.FillEllipse(brush, zone);
            using (var pen = new Pen(Theme.AccentMain, 2.5f * s)) g.DrawEllipse(pen, zone);
            float hx = c.X + zr * 0.7071f, hy = c.Y + zr * 0.7071f, hr = 5.5f * s;
            using (var brush = new SolidBrush(Theme.Accent)) g.FillEllipse(brush, hx - hr, hy - hr, 2 * hr, 2 * hr);

            // Grown in turbulence: the ring in use now, lighter, around the set one.
            float zrNow = zr;
            bool grown = radiusNowPx > radiusPx && !dragging;
            if (grown)
            {
                zrNow = Math.Min(Limits.DiagramRangePx, radiusNowPx) * k;
                using (var pen = new Pen(Theme.Alpha(Theme.Accent, 0.6), 1.5f * s))
                {
                    g.DrawEllipse(pen, c.X - zrNow, c.Y - zrNow, 2 * zrNow, 2 * zrNow);
                }
            }

            // The vibration peak, dashed.
            if (vibrationPx > 0.2)
            {
                float vr = (float)Math.Min(Limits.DiagramRangePx, vibrationPx) * k;
                using (var pen = new Pen(Theme.Warning, 1.5f * s))
                {
                    pen.DashStyle = DashStyle.Dash;
                    g.DrawEllipse(pen, c.X - vr, c.Y - vr, 2 * vr, 2 * vr);
                }
            }

            // The trail, oldest first, fading with age; the newest dot is larger.
            for (int i = 0; i < trail.Count; i++)
            {
                var p = trail[i];
                var at = Clamp(p.X * k, p.Y * k, R);
                double fade = 1.0 - Math.Min(1.0, p.AgeMs / (double)TrailMs);
                bool newest = i == trail.Count - 1;
                float dot = (newest ? 5f : 2.4f) * s;
                var colour = p.Passed ? Theme.Accent : Theme.TextMid;
                using (var brush = new SolidBrush(Theme.Alpha(colour, newest ? 1.0 : 0.15 + 0.7 * fade)))
                {
                    g.FillEllipse(brush, c.X + at.X - dot, c.Y + at.Y - dot, 2 * dot, 2 * dot);
                }
            }

            // The radius, under the ring; inside it, above its bottom, when that would leave the view.
            float labelH = 22 * s;
            float labelY = c.Y + zrNow + 4 * s;
            if (labelY + labelH > Height) labelY = c.Y + zrNow - 6 * s - labelH;
            string label = grown ? radiusPx + " → " + radiusNowPx + " px" : radiusPx + " px";
            TextRenderer.DrawText(g, label, Theme.Value,
                new Rectangle((int)(c.X - 90 * s), (int)labelY, (int)(180 * s), (int)labelH),
                Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
        }

        private static PointF Clamp(float x, float y, float r)
        {
            float d = (float)Math.Sqrt(x * x + y * y);
            if (d <= r || d == 0) return new PointF(x, y);
            return new PointF(x / d * r, y / d * r);
        }
    }
}
