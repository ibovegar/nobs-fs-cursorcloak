// The memory the layer (inside MSFS) and the CursorCloak app share: the app writes the
// settings, the layer writes what it sees (its state, counts, and the trail the diagram draws).
// A named file mapping created by the app; the layer opens it.
//
// The layout is fixed: src/LayerLink.cs reads and writes it by these offsets. Change both
// together, and bump NCC_SHARED_VERSION when a field moves.
#pragma once
#include <stdint.h>

#define NCC_SHARED_NAME L"Local\\NobsCursorCloak.Layer.2"
#define NCC_SHARED_MAGIC 0x4C43434Eu /* "NCCL" */
#define NCC_SHARED_VERSION 2
#define NCC_TRAIL_SIZE 4096

typedef struct NccTrailPoint
{
    float x;
    float y;
    int32_t passed;
    uint32_t t;
} NccTrailPoint;

typedef struct NccShared
{
    /* The app's (written by CursorCloak). */
    uint32_t magic;              /*  0 */
    int32_t version;             /*  4 */
    uint32_t appPid;             /*  8 the app's process: while it runs, the layer filters */
    int32_t enabled;             /* 12 filter in MSFS (VR) */
    int32_t radiusPx;            /* 16 */
    int32_t hideAfterMs;         /* 20 */
    int32_t recentreMs;          /* 24 */
    int32_t passWhileButtonHeld; /* 28 */
    int32_t adaptive;            /* 32 the ring grows with turbulence */
    int32_t calibrating;         /* 36 1 while the app calibrates: the layer measures the peak */
    int32_t smoothingPct;        /* 40 0: off, 1..100: how much what passes is smoothed */
    int32_t vrSession;           /* 44 written by the layer: 1 while MSFS runs a VR session */

    /* The layer's (written inside MSFS). */
    uint32_t layerPid;           /* 48 MSFS's process, 0 before the layer attached */
    int32_t hooked;              /* 52 1: the hook is in; 0: GetRawInputData not found; -1: failed */
    uint32_t lastPacketTick;     /* 56 GetTickCount of the last mouse packet */
    int32_t following;           /* 60 */
    int64_t blocked;             /* 64 */
    int64_t passed;              /* 72 */
    double calibrationPeak;      /* 80 */
    int32_t trailHead;           /* 88 index of the newest point, -1 before the first */
    int32_t trailCount;          /* 92 */
    int32_t radiusNow;           /* 96 the ring in use now, px (grown in turbulence) */
    int32_t reserved[7];         /* 100 */
    NccTrailPoint trail[NCC_TRAIL_SIZE]; /* 128 */
} NccShared;

#define NCC_SHARED_SIZE (128 + NCC_TRAIL_SIZE * 16)
