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
//   - Growing with turbulence (Adaptive): the ring in use is RadiusPx, or wider while the
//     recent shake needs it (the same rule as Calibrate: 30 % and 1 px outside the shake, up to
//     the largest ring), back to RadiusPx ShakeHoldMs after it calms. The shake is how far the
//     dot jumps from its own recent average while holding (a slow deliberate move holds the dot
//     at a steady offset: not shake), but not the last WakeLeadMs before the cursor wakes (the
//     start of a deliberate move), plus a burst that woke the cursor but ended about where it
//     began (a jolt: a deliberate move ends elsewhere). Nothing counts while a button is held.
//   - Aiming: while following, small moves that go somewhere (AimMinPx per ShakeWindowMs)
//     keep it following, even inside the ring. Just after use (GraceMs after it held again,
//     while MSFS still shows its cursor), a small, sustained nudge (the hand averaged over
//     NudgeFastMs moving NudgePx) wakes it without leaving the ring; shake averages out: it doesn't.
//   - Steadier aim (SmoothingPct): what passes is smoothed with a 1€ filter (an adaptive
//     low-pass): slow, careful moves a lot (so turbulence doesn't throw the aim off), fast ones
//     little (so they stay responsive). OutX / OutY are the deltas to send.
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
        /// <summary>The largest ring (as Limits.RadiusMax): the ring never grows past it.</summary>
        public const int LargestRadius = 50;
        /// <summary>Growing with turbulence: the shake is kept in buckets this long...</summary>
        public const int ShakeBucketMs = 50;
        /// <summary>...and counts this long: the ring is back to RadiusPx this long after it calms.</summary>
        public const int ShakeHoldMs = 4000;
        private const int ShakeBuckets = 96;
        /// <summary>The shake is the dot's distance from its own average over about this long.</summary>
        public const int ShakeMeanMs = 300;
        /// <summary>While following, the movement is judged (shake or deliberate) this often.</summary>
        public const int ShakeWindowMs = 400;
        /// <summary>While following, a stretch that went at least this far (and somewhere) is aiming.</summary>
        public const double AimMinPx = 2;
        /// <summary>Aiming is judged on the hand averaged over this long (shake cancels out).</summary>
        public const int AimAverageMs = 150;
        /// <summary>This long after the cursor held again, a small nudge wakes it (MSFS still shows it).</summary>
        public const int GraceMs = 3000;
        /// <summary>The nudge: the hand, averaged over NudgeFastMs, this far (plus half the shake) from where it rested...</summary>
        public const double NudgePx = 3;
        public const int NudgeFastMs = 25;
        /// <summary>...which follows the hand over this long (a slow drift is no nudge).</summary>
        public const int NudgeRestMs = 400;
        /// <summary>Steadier aim: the 1€ filter's cutoff, Hz, at 1 % (the least) and 100 % (the most).</summary>
        public const double SmoothLeastHz = 8.0;
        public const double SmoothMostHz = 0.5;
        /// <summary>The 1€ filter's speed coefficient: its cutoff rises this many Hz per count/s.</summary>
        public const double SmoothBeta = 0.003;
        /// <summary>The 1€ filter's speed estimate is smoothed at this cutoff, Hz.</summary>
        public const double SmoothSpeedHz = 1.0;

        // Settings (written by any thread).
        public volatile int RadiusPx = 12;
        public volatile int RecentreMs = 250;
        public volatile int HideAfterMs = 800;
        public volatile bool PassWhileButtonHeld = true;
        public volatile bool Adaptive;
        /// <summary>0: off; 1..100: how much what passes is smoothed.</summary>
        public volatile int SmoothingPct;

        // State (hook thread).
        private double handX, handY, anchorX, anchorY;
        private bool following;
        private int lastT;
        private bool hasLastT;
        private int lastOutside;
        private int buttonsDown;

        // Growing with turbulence (hook thread).
        private readonly double[] shakePeak = new double[ShakeBuckets];
        private readonly int[] shakeStart = new int[ShakeBuckets];
        private double joltPeak;
        private int joltT;
        private double episodeX, episodeY, episodePeak;
        private double dotMeanX, dotMeanY;
        private int windowT;
        private double windowX, windowY, windowPath, windowMinX, windowMaxX, windowMinY, windowMaxY;
        private bool windowButton;
        /// <summary>The last following window was shake: its pushes past the edge don't keep it following.</summary>
        private bool windowShake;
        private double aimX, aimY, windowAimX, windowAimY;
        private int aimT;
        private bool graceArmed;
        private int heldAgainT, nudgeT;
        private double nudgeX, nudgeY, restX, restY;
        private bool episodeButton;
        /// <summary>The recent shake, px (what the ring grows by), measured even when it may not grow.</summary>
        private double shakeNow;
        private volatile int radiusNow = 12;

        // Steadier aim (hook thread).
        private bool smoothing;
        private double smoothX, smoothY, speedX, speedY, sentX, sentY;
        private int smoothT;

        /// <summary>The deltas to send for the last move (smoothed; 0 when held back).</summary>
        public int OutX, OutY;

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

        /// <summary>The ring in use now, px: RadiusPx, or wider in turbulence (Adaptive).</summary>
        public int RadiusNow { get { return radiusNow; } }

        /// <summary>Forget the motion so far (the hook was just installed, or settings reset).</summary>
        public void Reset()
        {
            handX = handY = anchorX = anchorY = 0;
            following = false;
            hasLastT = false;
            buttonsDown = 0;
            trailCount = 0;
            trailHead = -1;
            Array.Clear(shakePeak, 0, ShakeBuckets);
            joltPeak = 0;
            dotMeanX = dotMeanY = 0;
            graceArmed = false;
            smoothing = false;
        }

        /// <summary>The ring for a shake of this size: 30 % and 1 px outside it (as Calibrate).</summary>
        public static int ShakeRadius(double shake)
        {
            return (int)Math.Ceiling(shake * 1.3 + 1);
        }

        /// <summary>The ring in use at t: RadiusPx, or wider while the recent shake needs it.</summary>
        private int CurrentRadius(int t)
        {
            int set = Math.Max(1, RadiusPx);
            double shake = 0;
            for (int i = 0; i < ShakeBuckets; i++)
            {
                int age = unchecked(t - shakeStart[i]);
                if (age >= WakeLeadMs && age < ShakeHoldMs && shakePeak[i] > shake) shake = shakePeak[i];
            }
            int joltAge = unchecked(t - joltT);
            if (joltPeak > shake && joltAge >= 0 && joltAge < ShakeHoldMs) shake = joltPeak;
            // Measured either way: a nudge must be clearly bigger than the shake (Nudged).
            shakeNow = shake;
            if (!Adaptive || shake <= 0) return set;
            return Math.Max(set, Math.Min(LargestRadius, ShakeRadius(shake)));
        }

        /// <summary>The shake while holding, kept in 50 ms buckets.</summary>
        private void RecordShake(int t, double offset)
        {
            int index = (int)(((uint)t / ShakeBucketMs) % ShakeBuckets);
            int start = unchecked(t - (int)((uint)t % ShakeBucketMs));
            if (shakeStart[index] != start)
            {
                shakeStart[index] = start;
                shakePeak[index] = 0;
            }
            if (offset > shakePeak[index]) shakePeak[index] = offset;
        }

        /// <summary>
        /// While following, every ShakeWindowMs: aiming or shake? The hand averaged over
        /// AimAverageMs (shake's back-and-forth cancels out) moving AimMinPx means aiming: it keeps
        /// the cursor following, even inside the ring. Otherwise, a stretch the hand travelled far
        /// in but ended about where it began (net under a third of the path) was shake: it grows
        /// the ring (the size of the box it shook in), and its pushes past the edge no longer keep
        /// the cursor following. Not while a button is held.
        /// </summary>
        private void FollowWindow(int t, int dx, int dy, bool first)
        {
            if (first)
            {
                aimX = handX;
                aimY = handY;
                aimT = t;
                windowShake = false;
            }
            else
            {
                int dt = unchecked(t - aimT);
                if (dt < 0) dt = 0;
                aimT = t;
                double k = 1.0 - Math.Exp(-dt / (double)AimAverageMs);
                aimX += (handX - aimX) * k;
                aimY += (handY - aimY) * k;
            }
            if (first || unchecked(t - windowT) >= ShakeWindowMs)
            {
                if (!first && !windowButton && windowPath > 0)
                {
                    double ax = aimX - windowAimX, ay = aimY - windowAimY;
                    double nx = handX - windowX, ny = handY - windowY;
                    if (Math.Sqrt(ax * ax + ay * ay) >= AimMinPx)
                    {
                        // Aiming: it keeps following (else it froze mid-aim and needed a big move).
                        lastOutside = t;
                        windowShake = false;
                    }
                    else if (Math.Sqrt(nx * nx + ny * ny) * 3 < windowPath)
                    {
                        double w = (windowMaxX - windowMinX) / 2, h = (windowMaxY - windowMinY) / 2;
                        double size = Math.Sqrt(w * w + h * h);
                        if (size > joltPeak || unchecked(t - joltT) >= ShakeHoldMs) joltPeak = size;
                        joltT = t;
                        windowShake = true;
                    }
                }
                windowT = t;
                windowX = windowMinX = windowMaxX = handX;
                windowY = windowMinY = windowMaxY = handY;
                windowAimX = aimX;
                windowAimY = aimY;
                windowPath = 0;
                windowButton = false;
                return;
            }
            windowPath += Math.Sqrt((double)dx * dx + (double)dy * dy);
            if (handX < windowMinX) windowMinX = handX;
            if (handX > windowMaxX) windowMaxX = handX;
            if (handY < windowMinY) windowMinY = handY;
            if (handY > windowMaxY) windowMaxY = handY;
            if (buttonsDown > 0) windowButton = true;
        }

        /// <summary>
        /// Just after the cursor was in use (GraceMs after it held again): a small, sustained nudge
        /// wakes it without leaving the ring. MSFS still shows its cursor then anyway. The hand is
        /// averaged over NudgeFastMs (shake's quick back-and-forth cancels out), and that average
        /// must move NudgePx from where the hand rested (which follows over NudgeRestMs, so a slow
        /// drift doesn't count).
        /// </summary>
        private bool Nudged(int t)
        {
            if (!graceArmed || unchecked(t - heldAgainT) >= GraceMs) return false;
            int dt = unchecked(t - nudgeT);
            if (dt < 0) dt = 0;
            nudgeT = t;
            double fast = 1.0 - Math.Exp(-dt / (double)NudgeFastMs);
            double rest = 1.0 - Math.Exp(-dt / (double)NudgeRestMs);
            nudgeX += (handX - nudgeX) * fast;
            nudgeY += (handY - nudgeY) * fast;
            restX += (nudgeX - restX) * rest;
            restY += (nudgeY - restY) * rest;
            double nx = nudgeX - restX, ny = nudgeY - restY;
            return Math.Sqrt(nx * nx + ny * ny) >= NudgePx + shakeNow / 2;
        }

        /// <summary>The cursor woke: the last WakeLeadMs held were the start of a move, not shake.</summary>
        private void ForgetRecentShake(int t)
        {
            for (int i = 0; i < ShakeBuckets; i++)
            {
                if (unchecked(t - shakeStart[i]) < WakeLeadMs + ShakeBucketMs) shakePeak[i] = 0;
            }
        }

        /// <summary>The 1€ filter's smoothing factor for a step of dt seconds at cutoff Hz.</summary>
        private static double Alpha(double dt, double cutoffHz)
        {
            double tau = 1.0 / (2 * Math.PI * cutoffHz);
            return dt / (dt + tau);
        }

        /// <summary>Rounds half away from zero (as C's round, which the layer uses).</summary>
        private static int RoundHalfAway(double value)
        {
            return (int)(value < 0 ? -Math.Floor(-value + 0.5) : Math.Floor(value + 0.5));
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
            int radius = CurrentRadius(t);
            radiusNow = radius;
            bool wasFollowing = following;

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
                if (Nudged(t) || dist > radius)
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
                // A push past the edge keeps it following, unless it is just shake.
                if (dist > radius && !windowShake) lastOutside = t;
                if (unchecked(t - lastOutside) > HideAfterMs)
                {
                    // Stopped: hold again, centred where the hand is now.
                    following = false;
                    anchorX = handX;
                    anchorY = handY;
                    ox = oy = 0;
                    // Just used: for GraceMs a small nudge wakes it again (Nudged).
                    graceArmed = true;
                    heldAgainT = t;
                    nudgeT = t;
                    nudgeX = restX = handX;
                    nudgeY = restY = handY;
                    pass = false;
                }
                else
                {
                    pass = true;
                }
            }

            // Growing with turbulence: what was shake, and what a deliberate move.
            if (!wasFollowing && following)
            {
                // Woke: the last moments held were this move's start. It begins where the hand was.
                ForgetRecentShake(t);
                episodeX = handX - dx;
                episodeY = handY - dy;
                episodePeak = 0;
                episodeButton = false;
            }
            if (following)
            {
                // A jolt's size: how far the hand went from where the burst began.
                double jx = handX - episodeX, jy = handY - episodeY;
                double away = Math.Sqrt(jx * jx + jy * jy);
                if (away > episodePeak) episodePeak = away;
                if (buttonsDown > 0) episodeButton = true;
                FollowWindow(t, dx, dy, !wasFollowing);
            }
            else if (wasFollowing)
            {
                // Held again: a burst that came back (within a third of how far it went) was a
                // jolt, not a move. Aiming ends where it went.
                double nx = handX - episodeX, ny = handY - episodeY;
                if (!episodeButton && Math.Sqrt(nx * nx + ny * ny) * 3 <= episodePeak)
                {
                    if (episodePeak > joltPeak || unchecked(t - joltT) >= ShakeHoldMs) joltPeak = episodePeak;
                    joltT = t;
                }
            }
            else if (buttonsDown == 0)
            {
                // Holding: the shake is how far the dot jumps from where it has been lately (a
                // steady offset, a slow deliberate move, is not shake).
                double km = 1.0 - Math.Exp(-dt / (double)ShakeMeanMs);
                dotMeanX += (ox - dotMeanX) * km;
                dotMeanY += (oy - dotMeanY) * km;
                double sx = ox - dotMeanX, sy = oy - dotMeanY;
                RecordShake(t, Math.Sqrt(sx * sx + sy * sy));
            }
            if (following) dotMeanX = dotMeanY = 0;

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

            Smooth(t, dx, dy, pass, !wasFollowing && following);

            if (pass) Passed++;
            else Blocked++;
            PushTrail(t, (float)ox, (float)oy, pass);
            return pass;
        }

        /// <summary>
        /// Steadier aim: what passes goes through a 1€ filter (an adaptive low-pass on the hand's
        /// position, its cutoff rising with speed), sent as whole counts with the rest carried.
        /// </summary>
        private void Smooth(int t, int dx, int dy, bool pass, bool woke)
        {
            int pct = SmoothingPct;
            if (!pass)
            {
                OutX = OutY = 0;
                smoothing = false;
                return;
            }
            if (pct <= 0)
            {
                OutX = dx;
                OutY = dy;
                smoothing = false;
                return;
            }
            if (!smoothing || woke)
            {
                // From where the hand was: the cursor starts where it stood.
                smoothing = true;
                smoothX = sentX = handX - dx;
                smoothY = sentY = handY - dy;
                speedX = speedY = 0;
                smoothT = t;
            }
            double dt = Math.Max(1, unchecked(t - smoothT)) / 1000.0;
            smoothT = t;
            double a = Alpha(dt, SmoothSpeedHz);
            speedX += a * (dx / dt - speedX);
            speedY += a * (dy / dt - speedY);
            double speed = Math.Sqrt(speedX * speedX + speedY * speedY);
            double least = SmoothLeastHz * Math.Pow(SmoothMostHz / SmoothLeastHz, Math.Min(100, pct) / 100.0);
            a = Alpha(dt, least + SmoothBeta * speed);
            smoothX += a * (handX - smoothX);
            smoothY += a * (handY - smoothY);
            OutX = RoundHalfAway(smoothX - sentX);
            OutY = RoundHalfAway(smoothY - sentY);
            sentX += OutX;
            sentY += OutY;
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
