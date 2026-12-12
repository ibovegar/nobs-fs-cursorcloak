// The filter's decision inside MSFS: the same model as src/CloakFilter.cs (OnMove), line for
// line, so the diagram means the same in VR. Change both together.
#pragma once
#include <stdint.h>

typedef struct NccFilterSettings
{
    int radiusPx;
    int hideAfterMs;
    int recentreMs;
    int passWhileButtonHeld;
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
} NccFilter;

void ncc_filter_reset(NccFilter* f);
void ncc_filter_button(NccFilter* f, int down);
/* A move of (dx, dy) at tick t: 1 when it passes, 0 when it is held back. */
int ncc_filter_move(NccFilter* f, const NccFilterSettings* s, uint32_t t, int dx, int dy);
