// When the mouse is turned off: pure logic (no Windows calls), so --self-test can drive it.
//
// MSFS wakes its cursor on any raw movement from the mouse, which no hook can hold back. So a
// mouse on the rig can also be turned off altogether (the helper disables the device), and a
// button on a game controller turns it back on. The mouse is only ever off while all of these
// hold, and comes back on the moment one stops: the mode isn't "never", MSFS is in front, the
// helper is ready, and the wake button's controller is connected (in "idle" mode also the
// filter's hook, which tells deliberate moves from vibration).
//
//   - "button": the wake button turns it off and on.
//   - "idle": also off by itself after AfterMs without a deliberate move (a movement that
//     passed the filter, a click, the wheel), counted from when it last could turn off or
//     was turned on, never while the filter is following the mouse.
//
// Runs on the hook thread only.
namespace NobsCursorCloak
{
    internal sealed class MouseOffRule
    {
        public string Mode = MouseOffModes.Never;
        public int AfterMs = 3000;

        private bool off;
        private bool could;
        private int quietSince;

        public bool Off { get { return off; } }

        /// <summary>
        /// Whether the mouse may be off now; when not, it is on. Returns true when Off changed.
        /// </summary>
        public bool SetAble(bool able, int now)
        {
            bool was = off;
            if (able && !could) quietSince = now;
            could = able;
            if (!able) off = false;
            return was != off;
        }

        /// <summary>The wake button (or the window / SimTools): on when off, off when it may be.</summary>
        public void Toggle(int now)
        {
            if (off) TurnOn(now);
            else if (could) off = true;
        }

        public void TurnOn(int now)
        {
            off = false;
            quietSince = now;
        }

        public void TurnOff()
        {
            if (could) off = true;
        }

        /// <summary>
        /// The idle check (a few times a second while it can apply). lastActivityAt: the last
        /// deliberate move, click or wheel turn. Returns true when it turned the mouse off.
        /// </summary>
        public bool Tick(int now, int lastActivityAt, bool following)
        {
            if (Mode != MouseOffModes.Idle || !could || off || following) return false;
            if (Age(now, lastActivityAt) < AfterMs || Age(now, quietSince) < AfterMs) return false;
            off = true;
            return true;
        }

        /// <summary>How long ago a tick time was (a time from the far past wraps around: long ago).</summary>
        private static int Age(int now, int at)
        {
            int age = unchecked(now - at);
            return age < 0 ? int.MaxValue : age;
        }

        /// <summary>The idle check applies (so its timer runs): idle mode, able, mouse on.</summary>
        public bool NeedsTicks
        {
            get { return Mode == MouseOffModes.Idle && could && !off; }
        }
    }
}
