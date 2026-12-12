// The layer's test harness, built as dist/obj/layer-test/FlightSimulator2024.exe (the layer
// only hooks a process with the sim's name). Not shipped.
//
//   FlightSimulator2024.exe --trace
//       Runs the C filter on a scripted motion and prints one line per move. The build compares
//       it with `Nobs CursorCloak.exe --filter-trace` (the C# filter): the two must be the same.
//   FlightSimulator2024.exe --layers <MSFS folder>
//       Asks the sim's own OpenXR loader which API layers it would load.
//   FlightSimulator2024.exe --live <layer dll> <seconds>
//       Loads the layer as the OpenXR loader does (its hook goes into this exe's import of
//       GetRawInputData), then reads the real mouse for <seconds> through it and counts how many
//       movements reached "the sim" and how many were held back. Needs the CursorCloak app running.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>

#define XR_NO_PROTOTYPES
#include <openxr/openxr.h>
#include <openxr/openxr_loader_negotiation.h>

#include "../src/filter.h"

/* ── --trace ────────────────────────────────────────────────────────────────────────── */

/* The same scripted motion as SelfTest.FilterTrace (C#): change both together. */
static int Trace(void)
{
    NccFilter f;
    memset(&f, 0, sizeof(f));
    NccFilterSettings s = { 10, 800, 250, 1 };
    uint32_t seed = 12345, t = 1000;
    for (int i = 0; i < 6000; i++)
    {
        seed = seed * 1103515245u + 12345u;
        int r = (int)((seed >> 16) & 0x7fff);
        int dx, dy;
        int phase = (i / 500) % 4;
        if (phase == 0) { dx = r % 9 - 4; dy = (r / 9) % 3 - 1; }          /* shake */
        else if (phase == 1) { dx = 2 + r % 2; dy = -(r % 2); }           /* deliberate move */
        else if (phase == 2) { dx = (i % 40 == 0) ? 1 : 0; dy = 0; }      /* slow drift */
        else { dx = r % 21 - 10; dy = (r / 21) % 21 - 10; }               /* rough shake */
        if (i == 3200) ncc_filter_button(&f, 1);
        if (i == 3300) ncc_filter_button(&f, 0);
        t += 1 + (uint32_t)(r % 3);
        if (dx == 0 && dy == 0) continue;
        int pass = ncc_filter_move(&f, &s, t, dx, dy);
        printf("%d %d %lld %lld\n", i, pass, (long long)floor(f.dotX * 1000.0 + 0.5), (long long)floor(f.dotY * 1000.0 + 0.5));
    }
    return 0;
}

/* ── --layers ───────────────────────────────────────────────────────────────────────── */

static int Layers(const char* msfsDir)
{
    char path[MAX_PATH];
    sprintf_s(path, sizeof(path), "%s\\openxr_loader.dll", msfsDir);
    HMODULE loader = LoadLibraryA(path);
    if (!loader)
    {
        printf("could not load %s\n", path);
        return 2;
    }
    PFN_xrEnumerateApiLayerProperties enumerate =
        (PFN_xrEnumerateApiLayerProperties)GetProcAddress(loader, "xrEnumerateApiLayerProperties");
    if (!enumerate) return 2;
    uint32_t count = 0;
    if (enumerate(0, &count, NULL) != XR_SUCCESS) return 2;
    XrApiLayerProperties props[32];
    if (count > 32) count = 32;
    for (uint32_t i = 0; i < count; i++)
    {
        props[i].type = XR_TYPE_API_LAYER_PROPERTIES;
        props[i].next = NULL;
    }
    if (enumerate(count, &count, props) != XR_SUCCESS) return 2;
    int ours = 0;
    for (uint32_t i = 0; i < count; i++)
    {
        printf("layer: %s (%s)\n", props[i].layerName, props[i].description);
        if (strcmp(props[i].layerName, "XR_APILAYER_NOBS_cursorcloak") == 0) ours = 1;
    }
    printf(ours ? "ours: registered\n" : "ours: NOT registered\n");
    return ours ? 0 : 1;
}

/* ── --live ─────────────────────────────────────────────────────────────────────────── */

typedef UINT(WINAPI* GetRawInputDataFn)(HRAWINPUT, UINT, LPVOID, PUINT, UINT);
static GetRawInputDataFn g_real;
static long g_moves, g_held, g_changed;

static LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    if (msg == WM_INPUT)
    {
        RAWINPUT original, seen;
        UINT size = sizeof(original);
        UINT a = g_real((HRAWINPUT)lParam, RID_INPUT, &original, &size, sizeof(RAWINPUTHEADER));
        size = sizeof(seen);
        /* Through this exe's import: the layer's hook when it is in. */
        UINT b = GetRawInputData((HRAWINPUT)lParam, RID_INPUT, &seen, &size, sizeof(RAWINPUTHEADER));
        if (a != (UINT)-1 && original.header.dwType == RIM_TYPEMOUSE &&
            (original.data.mouse.lLastX != 0 || original.data.mouse.lLastY != 0))
        {
            g_moves++;
            if (b == (UINT)-1 || (seen.data.mouse.lLastX == 0 && seen.data.mouse.lLastY == 0)) g_held++;
            else if (seen.data.mouse.lLastX != original.data.mouse.lLastX ||
                     seen.data.mouse.lLastY != original.data.mouse.lLastY) g_changed++;
        }
    }
    return DefWindowProcA(hwnd, msg, wParam, lParam);
}

static int Live(const char* dll, int seconds)
{
    HMODULE user32 = GetModuleHandleA("user32.dll");
    g_real = (GetRawInputDataFn)GetProcAddress(user32, "GetRawInputData");
    void* before = (void*)GetRawInputData;
    (void)before;

    HMODULE layer = LoadLibraryA(dll);
    if (!layer)
    {
        printf("could not load %s (error %lu)\n", dll, GetLastError());
        return 2;
    }
    PFN_xrNegotiateLoaderApiLayerInterface negotiate =
        (PFN_xrNegotiateLoaderApiLayerInterface)GetProcAddress(layer, "xrNegotiateLoaderApiLayerInterface");
    if (!negotiate)
    {
        printf("the layer exports no xrNegotiateLoaderApiLayerInterface\n");
        return 2;
    }
    XrNegotiateLoaderInfo info = { XR_LOADER_INTERFACE_STRUCT_LOADER_INFO, XR_LOADER_INFO_STRUCT_VERSION,
        sizeof(XrNegotiateLoaderInfo), 1, 1, XR_MAKE_VERSION(1, 0, 0), XR_MAKE_VERSION(1, 1, 43) };
    XrNegotiateApiLayerRequest request = { XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST,
        XR_API_LAYER_INFO_STRUCT_VERSION, sizeof(XrNegotiateApiLayerRequest) };
    XrResult result = negotiate(&info, "XR_APILAYER_NOBS_cursorcloak", &request);
    printf("negotiate: %d, interface %u, api %u.%u.%u, functions %s\n", (int)result, request.layerInterfaceVersion,
        XR_VERSION_MAJOR(request.layerApiVersion), XR_VERSION_MINOR(request.layerApiVersion),
        XR_VERSION_PATCH(request.layerApiVersion),
        request.getInstanceProcAddr && request.createApiLayerInstance ? "given" : "MISSING");
    if (result != XR_SUCCESS) return 1;

    WNDCLASSA wc = { 0 };
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = GetModuleHandleA(NULL);
    wc.lpszClassName = "NobsLayerHarness";
    RegisterClassA(&wc);
    HWND hwnd = CreateWindowA("NobsLayerHarness", "", 0, 0, 0, 0, 0, HWND_MESSAGE, NULL, wc.hInstance, NULL);
    RAWINPUTDEVICE device = { 0x01, 0x02, RIDEV_INPUTSINK, hwnd };
    if (!RegisterRawInputDevices(&device, 1, sizeof(device)))
    {
        printf("RegisterRawInputDevices failed (%lu)\n", GetLastError());
        return 2;
    }

    printf("reading the mouse for %d s...\n", seconds);
    fflush(stdout);
    DWORD end = GetTickCount() + (DWORD)seconds * 1000;
    while ((int)(end - GetTickCount()) > 0)
    {
        MSG msg;
        while (PeekMessageA(&msg, NULL, 0, 0, PM_REMOVE)) DispatchMessageA(&msg);
        MsgWaitForMultipleObjects(0, NULL, FALSE, 50, QS_ALLINPUT);
    }
    printf("moves: %ld, held back: %ld, changed otherwise: %ld\n", g_moves, g_held, g_changed);
    return 0;
}

/* ── --reload ───────────────────────────────────────────────────────────────────────── */

static XrResult NegotiateWith(HMODULE layer)
{
    PFN_xrNegotiateLoaderApiLayerInterface negotiate =
        (PFN_xrNegotiateLoaderApiLayerInterface)GetProcAddress(layer, "xrNegotiateLoaderApiLayerInterface");
    if (!negotiate) return XR_ERROR_INITIALIZATION_FAILED;
    XrNegotiateLoaderInfo info = { XR_LOADER_INTERFACE_STRUCT_LOADER_INFO, XR_LOADER_INFO_STRUCT_VERSION,
        sizeof(XrNegotiateLoaderInfo), 1, 1, XR_MAKE_VERSION(1, 0, 0), XR_MAKE_VERSION(1, 1, 43) };
    XrNegotiateApiLayerRequest request = { XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST,
        XR_API_LAYER_INFO_STRUCT_VERSION, sizeof(XrNegotiateApiLayerRequest) };
    return negotiate(&info, "XR_APILAYER_NOBS_cursorcloak", &request);
}

/*
 * What MSFS's OpenXR loader does: load the layer, negotiate, unload it, load it again and
 * negotiate again (several times). Then one call through this exe's import of GetRawInputData
 * (an invalid handle: Windows answers -1). The layer that crashed MSFS (12 Dec) overflowed the
 * stack here: the second copy took the first copy's hook for Windows' function.
 */
static int Reload(const char* dll)
{
    for (int round = 0; round < 3; round++)
    {
        HMODULE layer = LoadLibraryA(dll);
        if (!layer)
        {
            printf("could not load %s (error %lu)\n", dll, GetLastError());
            return 2;
        }
        XrResult result = NegotiateWith(layer);
        BOOL freed = FreeLibrary(layer);
        printf("round %d: negotiate %d, unloaded %s\n", round + 1, (int)result, freed ? "yes" : "no");
        if (result != XR_SUCCESS) return 1;
    }
    BYTE data[64];
    UINT size = sizeof(data);
    UINT answer = GetRawInputData((HRAWINPUT)1, RID_INPUT, data, &size, sizeof(RAWINPUTHEADER));
    printf("a call through the hook after reloading: answered %d, survived\n", (int)answer);
    return 0;
}

int main(int argc, char** argv)
{
    if (argc >= 3 && strcmp(argv[1], "--reload") == 0) return Reload(argv[2]);
    if (argc >= 2 && strcmp(argv[1], "--trace") == 0) return Trace();
    if (argc >= 3 && strcmp(argv[1], "--layers") == 0) return Layers(argv[2]);
    if (argc >= 4 && strcmp(argv[1], "--live") == 0) return Live(argv[2], atoi(argv[3]));
    printf("usage: --trace | --layers <MSFS folder> | --live <layer dll> <seconds>\n");
    return 2;
}
