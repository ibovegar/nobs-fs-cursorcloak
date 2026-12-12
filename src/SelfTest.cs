// `--self-test`: the filter's behaviour, checked without a mouse (the build runs it and fails
// if any check fails). Prints one line per check to stdout.
using System;
using System.Collections.Generic;
using System.IO;

namespace NobsCursorCloak
{
    internal static class SelfTest
    {
        private static int failures;
        private static TextWriter output;

        public static int Run()
        {
            output = Console.Out;
            failures = 0;

            VibrationInsideTheRingIsHeld();
            AFlickWakesTheCursor();
            SlowAimingKeepsFollowing();
            HoldsAgainAfterStopping();
            TheDotStaysOnTheEdge();
            AFlickIsNotVibration();
            SlowDriftNeverAddsUp();
            ButtonHeldPassesEverything();
            TrailIsThinnedOldestFirst();
            CalibrationPicksARingOutsideTheVibration();
            SettingsAreClamped();

            output.WriteLine(failures == 0 ? "self-test: all checks passed" : "self-test: " + failures + " check(s) FAILED");
            output.Flush();
            return failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// `--filter-trace`: the filter on a scripted motion, one line per move ("i pass dotX dotY",
        /// the dot in thousandths of a px). The VR layer's C filter prints the same for the same
        /// motion (layer/test/harness.c --trace) and the build compares the two: change both together.
        /// </summary>
        public static int FilterTrace()
        {
            var f = new CloakFilter();
            f.RadiusPx = 10;
            f.HideAfterMs = 800;
            f.RecentreMs = 250;
            f.PassWhileButtonHeld = true;
            var lines = new System.Text.StringBuilder();
            uint seed = 12345, t = 1000;
            for (int i = 0; i < 6000; i++)
            {
                seed = unchecked(seed * 1103515245u + 12345u);
                int r = (int)((seed >> 16) & 0x7fff);
                int dx, dy;
                int phase = (i / 500) % 4;
                if (phase == 0) { dx = r % 9 - 4; dy = (r / 9) % 3 - 1; }
                else if (phase == 1) { dx = 2 + r % 2; dy = -(r % 2); }
                else if (phase == 2) { dx = i % 40 == 0 ? 1 : 0; dy = 0; }
                else { dx = r % 21 - 10; dy = (r / 21) % 21 - 10; }
                if (i == 3200) f.OnButton(true);
                if (i == 3300) f.OnButton(false);
                t += 1 + (uint)(r % 3);
                if (dx == 0 && dy == 0) continue;
                bool pass = f.OnMove(unchecked((int)t), dx, dy);
                lines.Append(i).Append(' ').Append(pass ? 1 : 0).Append(' ')
                    .Append(Thousandths(f.LastDotX)).Append(' ').Append(Thousandths(f.LastDotY)).Append('\n');
            }
            Console.Out.Write(lines.ToString());
            Console.Out.Flush();
            return 0;
        }

        private static long Thousandths(float value)
        {
            return (long)Math.Floor(value * 1000.0 + 0.5);
        }

        private static void Check(string name, bool ok)
        {
            output.WriteLine((ok ? "  ok    " : "  FAIL  ") + name);
            if (!ok) failures++;
        }

        private static CloakFilter NewFilter()
        {
            var f = new CloakFilter();
            f.RadiusPx = 10;
            f.RecentreMs = 250;
            f.HideAfterMs = 800;
            return f;
        }

        /// <summary>
        /// Shakes the mouse around where it is: x within +-amplitude px, y within +-1 px (a
        /// vibration goes back and forth, it doesn't wander), one move per ms. Returns how many passed.
        /// </summary>
        private static int Shake(CloakFilter f, ref int t, int amplitude, int ms)
        {
            int passed = 0;
            int x = 0, y = 0;
            var random = new Random(7);
            for (int i = 0; i < ms; i++)
            {
                t++;
                int targetX = random.Next(-amplitude, amplitude + 1);
                int targetY = random.Next(-1, 2);
                if (f.OnMove(t, targetX - x, targetY - y)) passed++;
                x = targetX;
                y = targetY;
            }
            return passed;
        }

        private static void VibrationInsideTheRingIsHeld()
        {
            var f = NewFilter();
            int t = 1000;
            int passed = Shake(f, ref t, 4, 3000);
            Check("vibration of +-4 px inside a 10 px ring never moves the cursor", passed == 0 && !f.Following);
        }

        private static void AFlickWakesTheCursor()
        {
            var f = NewFilter();
            int t = 1000;
            Shake(f, ref t, 3, 500);
            bool passed = false;
            for (int i = 0; i < 10; i++) passed |= f.OnMove(t += 2, 3, 0);
            Check("a quick 30 px flick wakes the cursor", passed && f.Following);
        }

        private static void SlowAimingKeepsFollowing()
        {
            var f = NewFilter();
            int t = 1000;
            for (int i = 0; i < 10; i++) f.OnMove(t += 2, 3, 0);
            // Then 30 px/s for 2 s: one px every 33 ms.
            bool allPassed = true;
            for (int i = 0; i < 60; i++) allPassed &= f.OnMove(t += 33, 1, 0);
            Check("slow aiming at 30 px/s keeps the cursor following", allPassed && f.Following);
        }

        private static void HoldsAgainAfterStopping()
        {
            var f = NewFilter();
            int t = 1000;
            for (int i = 0; i < 10; i++) f.OnMove(t += 2, 3, 0);
            Shake(f, ref t, 2, 3000);
            int passedLater = Shake(f, ref t, 2, 1000);
            Check("after stopping, vibration is held again", !f.Following && passedLater == 0);
        }

        private static void TheDotStaysOnTheEdge()
        {
            var f = NewFilter();
            int t = 1000;
            // A long, fast move to the right: 300 px in 100 ms.
            for (int i = 0; i < 100; i++) f.OnMove(++t, 3, 0);
            double afterMove = f.OffsetPx;
            Check("after a 300 px move the dot sits on the ring's edge (" + afterMove.ToString("0.0") + " px)",
                f.Following && afterMove <= f.RadiusPx + 0.01 && afterMove >= f.RadiusPx - 1);
            // Then 3 px back to the left: inside the ring again.
            f.OnMove(++t, -3, 0);
            Check("a 3 px move back brings it inside the ring (" + f.OffsetPx.ToString("0.0") + " px)",
                f.OffsetPx < f.RadiusPx);
        }

        private static void AFlickIsNotVibration()
        {
            var f = NewFilter();
            int t = 1000;
            Shake(f, ref t, 3, 1000);
            double shaking = f.VibrationPeak(t);
            for (int i = 0; i < 30; i++) f.OnMove(t += 2, 2, 0);
            double afterFlick = f.VibrationPeak(t);
            Check("the vibration peak shows the shake (" + shaking.ToString("0.0") + " px), not a flick after it (" +
                  afterFlick.ToString("0.0") + " px)", shaking >= 2.5 && shaking <= 4.5 && afterFlick <= shaking + 0.01);
        }

        private static void SlowDriftNeverAddsUp()
        {
            var f = NewFilter();
            int t = 1000;
            // 1 px every 200 ms for a minute: 300 px of drift in all, 5 px/s.
            bool anyPassed = false;
            for (int i = 0; i < 300; i++) anyPassed |= f.OnMove(t += 200, 1, 0);
            Check("a slow 5 px/s drift (rig tilting the desk) never wakes the cursor", !anyPassed);
        }

        private static void ButtonHeldPassesEverything()
        {
            var f = NewFilter();
            int t = 1000;
            f.OnButton(true);
            bool passed = f.OnMove(t += 5, 1, 0);
            f.OnButton(false);
            Check("with a button held, a 1 px move passes (dragging a knob)", passed);
            f.PassWhileButtonHeld = false;
            f.Reset();
            f.OnButton(true);
            Check("...unless that option is off", !f.OnMove(t += 5, 1, 0));
        }

        private static void TrailIsThinnedOldestFirst()
        {
            var f = NewFilter();
            int t = 1000;
            for (int i = 0; i < 500; i++) f.OnMove(++t, i % 2 == 0 ? 1 : -1, 0);
            List<TrailPoint> trail = f.CopyTrail(t, 700, 40);
            bool ordered = true;
            for (int i = 1; i < trail.Count; i++) ordered &= trail[i].AgeMs <= trail[i - 1].AgeMs;
            Check("the trail is thinned to about 40 points, oldest first, ending with the newest",
                trail.Count >= 30 && trail.Count <= 42 && ordered && trail[trail.Count - 1].AgeMs == 0);
        }

        private static void CalibrationPicksARingOutsideTheVibration()
        {
            var f = NewFilter();
            int t = 1000;
            f.StartCalibration();
            Shake(f, ref t, 4, 3000);
            double peak = f.StopCalibration();
            int ring = FilterHost.RadiusForVibration(peak);
            f.RadiusPx = ring;
            f.Reset();
            int passed = Shake(f, ref t, 4, 3000);
            Check("calibration sets a ring the same vibration stays inside (peak " + peak.ToString("0.0") + " -> " + ring + " px)",
                peak > 3 && ring > peak && passed == 0);
        }

        private static void SettingsAreClamped()
        {
            var s = new Settings();
            var patch = new Dictionary<string, object>();
            patch["radiusPx"] = 9999;
            patch["hideAfterMs"] = 1;
            patch["enabled"] = false;
            patch["unknown"] = "ignored";
            s.Apply(patch);
            Check("settings from the API are clamped", s.RadiusPx == Limits.RadiusMax && s.HideAfterMs == Limits.HideAfterMin && !s.Enabled);
        }
    }
}
