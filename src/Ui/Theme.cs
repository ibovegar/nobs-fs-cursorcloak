// The Nobs look in WinForms: the plum colour theme of @nobs/ui (theme/themes.ts), the pink
// accent and the status colours. Keep these in step with the toolkit's palette.
using System.Drawing;
using System.Drawing.Drawing2D;

namespace NobsCursorCloak.Ui
{
    internal static class Theme
    {
        public static readonly Color BgDarker = Color.FromArgb(0x08, 0x07, 0x0A);
        public static readonly Color Bg = Color.FromArgb(0x0A, 0x09, 0x0F);
        public static readonly Color Card = Color.FromArgb(0x17, 0x14, 0x1E);
        public static readonly Color Raised = Color.FromArgb(0x1F, 0x1C, 0x28);
        public static readonly Color RaisedHover = Color.FromArgb(0x2C, 0x27, 0x36);
        public static readonly Color LineSubtle = Color.FromArgb(0x21, 0x1D, 0x28);
        public static readonly Color Hairline = Color.FromArgb(0x28, 0x23, 0x2E);
        public static readonly Color LineMid = Color.FromArgb(0x3D, 0x37, 0x47);
        public static readonly Color GlowRim = Color.FromArgb(0x49, 0x43, 0x5F);
        public static readonly Color GlowCard = Color.FromArgb(0x3B, 0x1F, 0x33);
        public static readonly Color TextDim = Color.FromArgb(0x89, 0x81, 0x94);
        public static readonly Color TextMid = Color.FromArgb(0xB3, 0xAC, 0xBC);
        public static readonly Color Text = Color.FromArgb(0xED, 0xE9, 0xEF);
        public static readonly Color Accent = Color.FromArgb(0xFF, 0x6B, 0x98);
        public static readonly Color AccentMain = Color.FromArgb(0xFF, 0x3D, 0x7A);
        public static readonly Color AccentDark = Color.FromArgb(0xB0, 0x15, 0x4C);
        public static readonly Color Success = Color.FromArgb(0x34, 0xD3, 0x99);
        public static readonly Color Warning = Color.FromArgb(0xF5, 0xA5, 0x24);
        public static readonly Color Danger = Color.FromArgb(0xFF, 0x8A, 0x7A);

        public static readonly Font Body = new Font("Segoe UI", 9.75f);
        /// <summary>A setting row's label ("Filter on"): the body size, semibold.</summary>
        public static readonly Font RowLabel = new Font("Segoe UI Semibold", 9.75f);
        public static readonly Font Small = new Font("Segoe UI", 8.5f);
        public static readonly Font Label = new Font("Segoe UI Semibold", 8f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 13f);
        public static readonly Font Section = new Font("Segoe UI Semibold", 10.5f);
        public static readonly Font Value = new Font("Consolas", 11f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 8.5f);

        public static Color Alpha(Color c, double alpha)
        {
            return Color.FromArgb((int)(alpha * 255), c);
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            if (d <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>The tone of a filter state: following = accent, holding = green, else quiet.</summary>
        public static Color StateColor(string state)
        {
            switch (state)
            {
                case "holding": return Success;
                case "following": return Accent;
                case "paused": return TextMid;
                default: return TextDim;
            }
        }
    }
}
