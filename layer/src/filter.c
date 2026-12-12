// See filter.h: src/CloakFilter.cs's OnMove in C.
#include "filter.h"
#include <math.h>
#include <string.h>

#define FOLLOW_LAG 4.0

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
    int radius = s->radiusPx > 1 ? s->radiusPx : 1;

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
        if (dist > radius)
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
        if (dist > radius) f->lastOutside = t;
        if ((int)(t - f->lastOutside) > s->hideAfterMs)
        {
            /* Stopped: hold again, centred where the hand is now. */
            f->following = 0;
            f->anchorX = f->handX;
            f->anchorY = f->handY;
            ox = oy = 0;
            pass = 0;
        }
        else
        {
            pass = 1;
        }
    }

    /* Following, the dot never goes past the ring: a push beyond its edge drags the ring along. */
    if (f->following && dist > radius)
    {
        double scale = radius / dist;
        f->anchorX = f->handX - ox * scale;
        f->anchorY = f->handY - oy * scale;
        ox *= scale;
        oy *= scale;
    }

    f->dotX = (float)ox;
    f->dotY = (float)oy;
    return pass;
}
