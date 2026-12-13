// See filter.h: src/CloakFilter.cs's OnMove in C, operation for operation.
#include "filter.h"
#include <math.h>
#include <string.h>

#define FOLLOW_LAG 4.0
#define WAKE_LEAD_MS 200
#define LARGEST_RADIUS 50
#define SHAKE_BUCKET_MS 50u
#define SHAKE_HOLD_MS 4000
#define SHAKE_MEAN_MS 300
#define SHAKE_WINDOW_MS 400
#define AIM_MIN_PX 2.0
#define AIM_AVERAGE_MS 150
#define GRACE_MS 3000
#define NUDGE_PX 3.0
#define NUDGE_FAST_MS 25
#define NUDGE_REST_MS 400
#define SMOOTH_LEAST_HZ 8.0
#define SMOOTH_MOST_HZ 0.5
#define SMOOTH_BETA 0.003
#define SMOOTH_SPEED_HZ 1.0
#define PI 3.14159265358979323846

void ncc_filter_reset(NccFilter* f)
{
    double peak = f->peak;
    memset(f, 0, sizeof(*f));
    f->peak = peak;
}

void ncc_filter_button(NccFilter* f, int down)
{
    f->buttonsDown += down ? 1 : -1;
    if (f->buttonsDown < 0) f->buttonsDown = 0;
}

static int ShakeRadius(double shake)
{
    return (int)ceil(shake * 1.3 + 1);
}

static int CurrentRadius(NccFilter* f, const NccFilterSettings* s, uint32_t t)
{
    int set = s->radiusPx > 1 ? s->radiusPx : 1;
    double shake = 0;
    for (int i = 0; i < NCC_SHAKE_BUCKETS; i++)
    {
        int age = (int)(t - f->shakeStart[i]);
        if (age >= WAKE_LEAD_MS && age < SHAKE_HOLD_MS && f->shakePeak[i] > shake) shake = f->shakePeak[i];
    }
    int joltAge = (int)(t - f->joltT);
    if (f->joltPeak > shake && joltAge >= 0 && joltAge < SHAKE_HOLD_MS) shake = f->joltPeak;
    /* Measured either way: a nudge must be clearly bigger than the shake (Nudged). */
    f->shakeNow = shake;
    if (!s->adaptive || shake <= 0) return set;
    int grown = ShakeRadius(shake);
    if (grown > LARGEST_RADIUS) grown = LARGEST_RADIUS;
    return grown > set ? grown : set;
}

static void RecordShake(NccFilter* f, uint32_t t, double offset)
{
    int index = (int)((t / SHAKE_BUCKET_MS) % NCC_SHAKE_BUCKETS);
    uint32_t start = t - (t % SHAKE_BUCKET_MS);
    if (f->shakeStart[index] != start)
    {
        f->shakeStart[index] = start;
        f->shakePeak[index] = 0;
    }
    if (offset > f->shakePeak[index]) f->shakePeak[index] = offset;
}

/* While following: aiming (keeps it following) or shake (grows the ring)? See CloakFilter.FollowWindow. */
static void FollowWindow(NccFilter* f, uint32_t t, int dx, int dy, int first)
{
    if (first)
    {
        f->aimX = f->handX;
        f->aimY = f->handY;
        f->aimT = t;
        f->windowShake = 0;
    }
    else
    {
        int dt = (int)(t - f->aimT);
        if (dt < 0) dt = 0;
        f->aimT = t;
        double k = 1.0 - exp(-dt / (double)AIM_AVERAGE_MS);
        f->aimX += (f->handX - f->aimX) * k;
        f->aimY += (f->handY - f->aimY) * k;
    }
    if (first || (int)(t - f->windowT) >= SHAKE_WINDOW_MS)
    {
        if (!first && !f->windowButton && f->windowPath > 0)
        {
            double ax = f->aimX - f->windowAimX, ay = f->aimY - f->windowAimY;
            double nx = f->handX - f->windowX, ny = f->handY - f->windowY;
            if (sqrt(ax * ax + ay * ay) >= AIM_MIN_PX)
            {
                f->lastOutside = t;
                f->windowShake = 0;
            }
            else if (sqrt(nx * nx + ny * ny) * 3 < f->windowPath)
            {
                double w = (f->windowMaxX - f->windowMinX) / 2, h = (f->windowMaxY - f->windowMinY) / 2;
                double size = sqrt(w * w + h * h);
                if (size > f->joltPeak || (int)(t - f->joltT) >= SHAKE_HOLD_MS) f->joltPeak = size;
                f->joltT = t;
                f->windowShake = 1;
            }
        }
        f->windowT = t;
        f->windowX = f->windowMinX = f->windowMaxX = f->handX;
        f->windowY = f->windowMinY = f->windowMaxY = f->handY;
        f->windowAimX = f->aimX;
        f->windowAimY = f->aimY;
        f->windowPath = 0;
        f->windowButton = 0;
        return;
    }
    f->windowPath += sqrt((double)dx * dx + (double)dy * dy);
    if (f->handX < f->windowMinX) f->windowMinX = f->handX;
    if (f->handX > f->windowMaxX) f->windowMaxX = f->handX;
    if (f->handY < f->windowMinY) f->windowMinY = f->handY;
    if (f->handY > f->windowMaxY) f->windowMaxY = f->handY;
    if (f->buttonsDown > 0) f->windowButton = 1;
}

/* Just after use: a small, sustained nudge wakes it. See CloakFilter.Nudged. */
static int Nudged(NccFilter* f, uint32_t t)
{
    if (!f->graceArmed || (int)(t - f->heldAgainT) >= GRACE_MS) return 0;
    int dt = (int)(t - f->nudgeT);
    if (dt < 0) dt = 0;
    f->nudgeT = t;
    double fast = 1.0 - exp(-dt / (double)NUDGE_FAST_MS);
    double rest = 1.0 - exp(-dt / (double)NUDGE_REST_MS);
    f->nudgeX += (f->handX - f->nudgeX) * fast;
    f->nudgeY += (f->handY - f->nudgeY) * fast;
    f->restX += (f->nudgeX - f->restX) * rest;
    f->restY += (f->nudgeY - f->restY) * rest;
    double nx = f->nudgeX - f->restX, ny = f->nudgeY - f->restY;
    return sqrt(nx * nx + ny * ny) >= NUDGE_PX + f->shakeNow / 2;
}

static void ForgetRecentShake(NccFilter* f, uint32_t t)
{
    for (int i = 0; i < NCC_SHAKE_BUCKETS; i++)
    {
        if ((int)(t - f->shakeStart[i]) < WAKE_LEAD_MS + (int)SHAKE_BUCKET_MS) f->shakePeak[i] = 0;
    }
}

static double Alpha(double dt, double cutoffHz)
{
    double tau = 1.0 / (2 * PI * cutoffHz);
    return dt / (dt + tau);
}

static int RoundHalfAway(double value)
{
    return (int)(value < 0 ? -floor(-value + 0.5) : floor(value + 0.5));
}

static void Smooth(NccFilter* f, const NccFilterSettings* s, uint32_t t, int dx, int dy, int pass, int woke)
{
    int pct = s->smoothingPct;
    if (!pass)
    {
        f->outX = f->outY = 0;
        f->smoothing = 0;
        return;
    }
    if (pct <= 0)
    {
        f->outX = dx;
        f->outY = dy;
        f->smoothing = 0;
        return;
    }
    if (!f->smoothing || woke)
    {
        f->smoothing = 1;
        f->smoothX = f->sentX = f->handX - dx;
        f->smoothY = f->sentY = f->handY - dy;
        f->speedX = f->speedY = 0;
        f->smoothT = t;
    }
    int ms = (int)(t - f->smoothT);
    double dt = (ms > 1 ? ms : 1) / 1000.0;
    f->smoothT = t;
    double a = Alpha(dt, SMOOTH_SPEED_HZ);
    f->speedX += a * (dx / dt - f->speedX);
    f->speedY += a * (dy / dt - f->speedY);
    double speed = sqrt(f->speedX * f->speedX + f->speedY * f->speedY);
    double least = SMOOTH_LEAST_HZ * pow(SMOOTH_MOST_HZ / SMOOTH_LEAST_HZ, (pct < 100 ? pct : 100) / 100.0);
    a = Alpha(dt, least + SMOOTH_BETA * speed);
    f->smoothX += a * (f->handX - f->smoothX);
    f->smoothY += a * (f->handY - f->smoothY);
    f->outX = RoundHalfAway(f->smoothX - f->sentX);
    f->outY = RoundHalfAway(f->smoothY - f->sentY);
    f->sentX += f->outX;
    f->sentY += f->outY;
}

int ncc_filter_move(NccFilter* f, const NccFilterSettings* s, uint32_t t, int dx, int dy)
{
    int dt = f->hasLastT ? (int)(t - f->lastT) : 0;
    if (dt < 0) dt = 0;
    if (dt > 5000) dt = 5000;
    f->lastT = t;
    f->hasLastT = 1;

    /* The anchor moves toward where the hand was, then the hand moves. */
    double tau = (double)(s->recentreMs > 1 ? s->recentreMs : 1) * (f->following ? FOLLOW_LAG : 1.0);
    double k = 1.0 - exp(-dt / tau);
    f->anchorX += (f->handX - f->anchorX) * k;
    f->anchorY += (f->handY - f->anchorY) * k;
    f->handX += dx;
    f->handY += dy;

    double ox = f->handX - f->anchorX;
    double oy = f->handY - f->anchorY;
    double dist = sqrt(ox * ox + oy * oy);
    int radius = CurrentRadius(f, s, t);
    f->radiusNow = radius;
    int wasFollowing = f->following;

    if (dist > f->peak) f->peak = dist;

    int pass;
    if (f->buttonsDown > 0 && s->passWhileButtonHeld)
    {
        f->following = 1;
        f->lastOutside = t;
        pass = 1;
    }
    else if (!f->following)
    {
        if (Nudged(f, t) || dist > radius)
        {
            f->following = 1;
            f->lastOutside = t;
            pass = 1;
        }
        else
        {
            pass = 0;
        }
    }
    else
    {
        /* A push past the edge keeps it following, unless it is just shake. */
        if (dist > radius && !f->windowShake) f->lastOutside = t;
        if ((int)(t - f->lastOutside) > s->hideAfterMs)
        {
            /* Stopped: hold again, centred where the hand is now; for a while a nudge wakes it. */
            f->following = 0;
            f->anchorX = f->handX;
            f->anchorY = f->handY;
            ox = oy = 0;
            f->graceArmed = 1;
            f->heldAgainT = t;
            f->nudgeT = t;
            f->nudgeX = f->restX = f->handX;
            f->nudgeY = f->restY = f->handY;
            pass = 0;
        }
        else
        {
            pass = 1;
        }
    }

    /* Growing with turbulence: what was shake, and what a deliberate move. */
    if (!wasFollowing && f->following)
    {
        ForgetRecentShake(f, t);
        f->episodeX = f->handX - dx;
        f->episodeY = f->handY - dy;
        f->episodePeak = 0;
        f->episodeButton = 0;
    }
    if (f->following)
    {
        double jx = f->handX - f->episodeX, jy = f->handY - f->episodeY;
        double away = sqrt(jx * jx + jy * jy);
        if (away > f->episodePeak) f->episodePeak = away;
        if (f->buttonsDown > 0) f->episodeButton = 1;
        FollowWindow(f, t, dx, dy, !wasFollowing);
    }
    else if (wasFollowing)
    {
        double nx = f->handX - f->episodeX, ny = f->handY - f->episodeY;
        if (!f->episodeButton && sqrt(nx * nx + ny * ny) * 3 <= f->episodePeak)
        {
            if (f->episodePeak > f->joltPeak || (int)(t - f->joltT) >= SHAKE_HOLD_MS) f->joltPeak = f->episodePeak;
            f->joltT = t;
        }
    }
    else if (f->buttonsDown == 0)
    {
        double km = 1.0 - exp(-dt / (double)SHAKE_MEAN_MS);
        f->dotMeanX += (ox - f->dotMeanX) * km;
        f->dotMeanY += (oy - f->dotMeanY) * km;
        double sx = ox - f->dotMeanX, sy = oy - f->dotMeanY;
        RecordShake(f, t, sqrt(sx * sx + sy * sy));
    }
    if (f->following) f->dotMeanX = f->dotMeanY = 0;

    /* Following, the dot never goes past the ring: a push beyond its edge drags the ring along. */
    if (f->following && dist > radius)
    {
        double scale = radius / dist;
        f->anchorX = f->handX - ox * scale;
        f->anchorY = f->handY - oy * scale;
        ox *= scale;
        oy *= scale;
    }

    Smooth(f, s, t, dx, dy, pass, !wasFollowing && f->following);

    f->dotX = (float)ox;
    f->dotY = (float)oy;
    return pass;
}
