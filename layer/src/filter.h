// The filter's decision inside MSFS: the same model as src/CloakFilter.cs (OnMove, with the ring
// growing in turbulence and the steadier aim), operation for operation, so the diagram means the
// same in VR. Change both together: the build compares them move for move.
#pragma once
#include <stdint.h>

#define NCC_SHAKE_BUCKETS 96

typedef struct NccFilterSettings
{
    int radiusPx;
    int hideAfterMs;
    int recentreMs;
    int passWhileButtonHeld;
    /* The ring grows with turbulence. */
    int adaptive;
    /* 0: off; 1..100: how much what passes is smoothed. */
    int smoothingPct;
} NccFilterSettings;

typedef struct NccFilter
{
    double handX, handY, anchorX, anchorY;
    int following;
    int hasLastT;
    uint32_t lastT;
    uint32_t lastOutside;
    int buttonsDown;
    /* The dot after the last move (offset from the ring's centre), for the trail. */
    float dotX, dotY;
    /* The largest offset since calibration started. */
    double peak;

    /* Growing with turbulence. */
    double shakePeak[NCC_SHAKE_BUCKETS];
    uint32_t shakeStart[NCC_SHAKE_BUCKETS];
    double joltPeak;
    uint32_t joltT;
    double episodeX, episodeY, episodePeak;
    int episodeButton;
    double dotMeanX, dotMeanY;
    uint32_t windowT;
    double windowX, windowY, windowPath, windowMinX, windowMaxX, windowMinY, windowMaxY;
    int windowButton;
    /* The last following window was shake: its pushes past the edge don't keep it following. */
    int windowShake;
    double aimX, aimY, windowAimX, windowAimY;
    uint32_t aimT;
    /* Just after use: a small nudge wakes it. */
    int graceArmed;
    uint32_t heldAgainT, nudgeT;
    double nudgeX, nudgeY, restX, restY;
    /* The recent shake, px, measured even when the ring may not grow. */
    double shakeNow;
    /* The ring in use for the last move, px. */
    int radiusNow;

    /* Steadier aim. */
    int smoothing;
    double smoothX, smoothY, speedX, speedY, sentX, sentY;
    uint32_t smoothT;
    /* The deltas to send for the last move (smoothed; 0 when held back). */
    int outX, outY;
} NccFilter;

void ncc_filter_reset(NccFilter* f);
void ncc_filter_button(NccFilter* f, int down);
/* A move of (dx, dy) at tick t: 1 when it passes (send outX, outY), 0 when it is held back. */
int ncc_filter_move(NccFilter* f, const NccFilterSettings* s, uint32_t t, int dx, int dy);
