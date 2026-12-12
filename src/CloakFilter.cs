// The filter's decision, as pure logic (no Windows calls), so --self-test can drive it.
//
// The model, which the circle diagram draws exactly:
//   - Every mouse movement moves a "hand" point, whether the cursor moves or not.
//   - An anchor follows the hand slowly (it re-centres with time constant RecentreMs), so a
//     slow drift (the rig tilting the desk) never adds up.
//   - The hand's offset from the anchor is the dot in the diagram. The deadzone is a circle
//     of RadiusPx around the anchor (the ring).
//   - Holding: while the dot stays inside the ring, every movement is swallowed and the
//     cursor stays put. Vibration shakes the dot around the centre but never out of the ring.
//   - Following: once the dot leaves the ring, movements pass and the cursor moves. The dot
//     stays on the ring's edge: a push past it drags the ring along, so moving back the other
//     way brings the dot inside at once. The anchor re-centres four times slower then, so slow,
//     careful aiming keeps pushing on the edge. After HideAfterMs without a push past the edge,
//     it holds again.
//
// Threads: OnMove / OnButton run on the hook thread only. Settings are plain fields written
// by other threads (single values, atomic on 64-bit); readers (window, API) read the stats
// and copy the trail without locks: a torn sample at worst draws one dot slightly off.
using System;
using System.Collections.Generic;

namespace NobsCursorCloak
{
    internal struct TrailPoint
    {
        public float X;
        public float Y;
        /// <summary>The movement passed (the cursor moved).</summary>
        public bool Passed;
        public int AgeMs;
    }

    internal sealed class CloakFilter
    {
        /// <summary>In Following, the anchor re-centres this many times slower.</summary>
        public const double FollowLag = 4.0;
        /// <summary>The vibration peak is the largest offset while holding, over this long.</summary>
        public const int PeakHoldMs = 2000;
        /// <summary>
        /// Held-back movement this soon before the cursor wakes is the start of a deliberate move,
        /// not vibration: the vibration peak leaves it out.
        /// </summary>
        public const int WakeLeadMs = 200;
        /// <summary>The trail kept: 4 s of a 1000 Hz mouse (the vibration peak reads 2 s of it).</summary>
        private const int TrailSize = 4096;

        // Settings (written by any thread).
        public volatile int RadiusPx = 12;
        public volatile int RecentreMs = 250;
        public volatile int HideAfterMs = 800;
        public volatile bool PassWhileButtonHeld = true;

        // State (hook thread).
        private double handX, handY, anchorX, anchorY;
        private bool following;
        private int lastT;
        private bool hasLastT;
        private int lastOutside;
        private int buttonsDown;

        // Stats (written by the hook thread, read by others).
        public long Blocked;
        public long Passed;
        private volatile bool calibrating;
        private double calibrationPeak;

        // Trail for the diagram.
        private readonly float[] trailX = new float[TrailSize];
        private readonly float[] trailY = new float[TrailSize];
        private readonly bool[] trailPassed = new bool[TrailSize];
        private readonly int[] trailT = new int[TrailSize];
        private volatile int trailCount;
        private volatile int trailHead = -1;

        public bool Following { get { return following; } }

        /// <summary>Forget the motion so far (the hook was just installed, or settings reset).</summary>
        public void Reset()
        {
            handX = handY = anchorX = anchorY = 0;
            following = false;
            hasLastT = false;
            buttonsDown = 0;
            trailCount = 0;
            trailHead = -1;
        }

        public void OnButton(bool down)
        {
            buttonsDown = Math.Max(0, buttonsDown + (down ? 1 : -1));
        }

        /// <summary>
        /// A mouse movement of (dx, dy) px at time t (ms, the system tick). Returns true when it
        /// should pass (move the cursor), false when it should be swallowed.
        /// </summary>
        public bool OnMove(int t, int dx, int dy)
        {
            int dt = hasLastT ? unchecked(t - lastT) : 0;
            if (dt < 0) dt = 0;
            if (dt > 5000) dt = 5000;
            lastT = t;
            hasLastT = true;

            // The anchor moves toward where the hand was, then the hand moves.
            double tau = Math.Max(1, RecentreMs) * (following ? FollowLag : 1.0);
            double k = 1.0 - Math.Exp(-dt / tau);
            anchorX += (handX - anchorX) * k;
            anchorY += (handY - anchorY) * k;
            handX += dx;
            handY += dy;

            double ox = handX - anchorX;
            double oy = handY - anchorY;
            double dist = Math.Sqrt(ox * ox + oy * oy);
            int radius = Math.Max(1, RadiusPx);

            if (calibrating && dist > calibrationPeak) calibrationPeak = dist;

            bool pass;
            if (buttonsDown > 0 && PassWhileButtonHeld)
            {
                following = true;
                lastOutside = t;
                pass = true;
            }
            else if (!following)
            {
                if (dist > radius)
                {
                    following = true;
                    lastOutside = t;
                    pass = true;
                }
                else
                {
                    pass = false;
                }
            }
            else
            {
                if (dist > radius) lastOutside = t;
                if (unchecked(t - lastOutside) > HideAfterMs)
                {
                    // Stopped: hold again, centred where the hand is now.
                    following = false;
                    anchorX = handX;
                    anchorY = handY;
                    ox = oy = 0;
                    pass = false;
                }
                else
                {
                    pass = true;
                }
            }

            // Following, the dot never goes past the ring: a push beyond its edge drags the ring
            // along (the anchor), so the dot stays on the edge and a small move brings it back in.
            if (following && dist > radius)
            {
                double scale = radius / dist;
                anchorX = handX - ox * scale;
                anchorY = handY - oy * scale;
                ox *= scale;
                oy *= scale;
            }

            if (pass) Passed++;
            else Blocked++;
            PushTrail(t, (float)ox, (float)oy, pass);
            return pass;
        }

        /// <summary>The dot after the last move, as the trail holds it (for --filter-trace).</summary>
        public float LastDotX { get { return trailHead < 0 ? 0 : trailX[trailHead]; } }
        public float LastDotY { get { return trailHead < 0 ? 0 : trailY[trailHead]; } }

        /// <summary>The dot's distance from the ring's centre now, px (for --self-test).</summary>
        public double OffsetPx
        {
            get
            {
                double ox = handX - anchorX, oy = handY - anchorY;
                return Math.Sqrt(ox * ox + oy * oy);
            }
        }

        /// <summary>
        /// How much the rig shakes the mouse: the largest offset of the held-back movement over the
        /// last 2 s, from the trail, leaving out the start of deliberate moves (the WakeLeadMs
        /// before the cursor woke). Read by the window and the API, not on the hook thread.
        /// </summary>
        public double VibrationPeak(int now)
        {
            return PeakOf(trailX, trailY, trailPassed, trailT, trailHead, trailCount, now);
        }

        /// <summary>VibrationPeak over a trail (this filter's, or the VR layer's: LayerLink).</summary>
        public static double PeakOf(float[] trailX, float[] trailY, bool[] trailPassed, int[] trailT, int head,
            int count, int now)
        {
            double peakSquared = 0;
            bool anyPassed = false;
            int nextPassedAt = 0;
            for (int i = 0; i < count; i++)
            {
                int index = ((head - i) % TrailSize + TrailSize) % TrailSize;
                int at = trailT[index];
                int age = unchecked(now - at);
                if (age > PeakHoldMs || age < -1000) break;
                if (trailPassed[index])
                {
                    anyPassed = true;
                    nextPassedAt = at;
                    continue;
                }
                if (anyPassed && unchecked(nextPassedAt - at) <= WakeLeadMs) continue;
                double x = trailX[index], y = trailY[index];
                double d = x * x + y * y;
                if (d > peakSquared) peakSquared = d;
            }
            return Math.Sqrt(peakSquared);
        }

        public void StartCalibration()
        {
            calibrationPeak = 0;
            calibrating = true;
        }

        /// <summary>Stops measuring; returns the largest offset seen while it ran.</summary>
        public double StopCalibration()
        {
            calibrating = false;
            return calibrationPeak;
        }

        public bool Calibrating { get { return calibrating; } }

        private void PushTrail(int t, float x, float y, bool passed)
        {
            int next = (trailHead + 1) % TrailSize;
            trailX[next] = x;
            trailY[next] = y;
            trailPassed[next] = passed;
            trailT[next] = t;
            trailHead = next;
            if (trailCount < TrailSize) trailCount++;
        }

        /// <summary>The offsets of the last windowMs, oldest first, at most maxPoints (evenly thinned).</summary>
        public List<TrailPoint> CopyTrail(int now, int windowMs, int maxPoints)
        {
            return TrailOf(trailX, trailY, trailPassed, trailT, trailHead, trailCount, now, windowMs, maxPoints);
        }

        /// <summary>CopyTrail over a trail (this filter's, or the VR layer's: LayerLink).</summary>
        public static List<TrailPoint> TrailOf(float[] trailX, float[] trailY, bool[] trailPassed, int[] trailT,
            int head, int count, int now, int windowMs, int maxPoints)
        {
            var newestFirst = new List<TrailPoint>();
            for (int i = 0; i < count; i++)
            {
                int index = ((head - i) % TrailSize + TrailSize) % TrailSize;
                int age = unchecked(now - trailT[index]);
                if (age > windowMs || age < -1000) break;
                var p = new TrailPoint();
                p.X = trailX[index];
                p.Y = trailY[index];
                p.Passed = trailPassed[index];
                p.AgeMs = Math.Max(0, age);
                newestFirst.Add(p);
            }
            var result = new List<TrailPoint>();
            if (newestFirst.Count == 0) return result;
            double step = Math.Max(1.0, newestFirst.Count / (double)Math.Max(1, maxPoints));
            // Always keep the newest point (index 0), thin the rest.
            int last = -1;
            for (double i = newestFirst.Count - 1; i >= 0; i -= step)
            {
                last = (int)i;
                result.Add(newestFirst[last]);
            }
            if (last != 0) result.Add(newestFirst[0]);
            return result;
        }
    }
}
