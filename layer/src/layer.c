// Nobs CursorCloak's OpenXR API layer: the deadzone inside MSFS, in VR.
//
// MSFS reads the mouse with GetRawInputData (raw input), which no hook outside the sim can
// hold back. As an implicit OpenXR layer this DLL is loaded into MSFS when it starts VR. It
// passes every OpenXR call through untouched; its only job is to point MSFS's import of
// GetRawInputData (its import address table, in MSFS's own process only) at a function that
// calls the real one and then runs the deadzone on the mouse's movement: held back, the
// movement reaches MSFS as nothing. Clicks, the wheel, software-made and absolute movement
// always pass.
//
// It filters only while MSFS runs a VR session (between its xrBeginSession and xrEndSession,
// the only OpenXR calls it wraps), and only while the CursorCloak app runs (its settings in
// shared memory, src/shared.h, and its process alive); otherwise everything passes, as without
// the layer. In any other OpenXR app it does nothing at all.
//
// Cost: per mouse packet, the filter's arithmetic (well under a microsecond). Nothing runs
// between packets; nothing is allocated per packet.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stddef.h>
#include <stdio.h>
#include <string.h>

#define XR_NO_PROTOTYPES
#include <openxr/openxr.h>
#include <openxr/openxr_loader_negotiation.h>

#include "filter.h"
#include "shared.h"

#define LAYER_NAME "XR_APILAYER_NOBS_cursorcloak"
/* How often, at most, to look for the app (its shared memory and whether it still runs). */
#define APP_CHECK_MS 2000

typedef UINT(WINAPI* GetRawInputDataFn)(HRAWINPUT, UINT, LPVOID, PUINT, UINT);

static GetRawInputDataFn g_realGetRawInputData;
static PFN_xrGetInstanceProcAddr g_nextGetInstanceProcAddr;
static PFN_xrBeginSession g_nextBeginSession;
static PFN_xrEndSession g_nextEndSession;
static PFN_xrDestroySession g_nextDestroySession;
/* MSFS runs a VR session (begun, not yet ended): only then is the mouse filtered. */
static volatile LONG g_vrSession;
/* Set when the session ends: the mouse thread resets the filter (it owns it). */
static volatile LONG g_resetFilter;
static LONG g_hookTried;
/* 1: the hook is in; 0: GetRawInputData not in MSFS's imports; -1: the patch failed. */
static int g_hookResult;

static HANDLE g_mapping;
static volatile NccShared* g_shared;
static HANDLE g_app;
static uint32_t g_appPid;
static DWORD g_lastAppCheck;
static int g_appChecked;

static NccFilter g_filter;
static int g_lastCalibrating;
static HRAWINPUT g_lastPacket;
static int g_lastPass = 1;
static LONG g_lastOutX, g_lastOutY;

/* The layout the app reads by these offsets (src/LayerLink.cs). */
_Static_assert(offsetof(NccShared, adaptive) == 32, "shared layout");
_Static_assert(offsetof(NccShared, smoothingPct) == 40, "shared layout");
_Static_assert(offsetof(NccShared, vrSession) == 44, "shared layout");
_Static_assert(offsetof(NccShared, layerPid) == 48, "shared layout");
_Static_assert(offsetof(NccShared, radiusNow) == 96, "shared layout");
_Static_assert(offsetof(NccShared, trail) == 128, "shared layout");
_Static_assert(sizeof(NccShared) == NCC_SHARED_SIZE, "shared layout");

/* ── Time: 1 ms steps (GetTickCount moves in 16 ms ones), on GetTickCount's scale ──────── */

static LARGE_INTEGER g_qpcFrequency, g_qpcStart;
static DWORD g_tickStart;

/* Milliseconds on the system tick's scale (the app's trail ages), from the performance counter. */
static DWORD NowMs(void)
{
    LARGE_INTEGER now;
    if (g_qpcFrequency.QuadPart == 0)
    {
        QueryPerformanceFrequency(&g_qpcFrequency);
        QueryPerformanceCounter(&g_qpcStart);
        g_tickStart = GetTickCount();
    }
    QueryPerformanceCounter(&now);
    return g_tickStart + (DWORD)((now.QuadPart - g_qpcStart.QuadPart) * 1000 / g_qpcFrequency.QuadPart);
}

/* ── Log (a few lines per session, into the app's log) ──────────────────────────────── */

static void LogLine(const char* text)
{
    char path[MAX_PATH];
    DWORD n = GetEnvironmentVariableA("LOCALAPPDATA", path, MAX_PATH);
    if (n == 0 || n > MAX_PATH - 64) return;
    strcat_s(path, MAX_PATH, "\\Nobs CursorCloak");
    CreateDirectoryA(path, NULL);
    strcat_s(path, MAX_PATH, "\\cursorcloak.log");
    HANDLE file = CreateFileA(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return;
    SYSTEMTIME now;
    GetLocalTime(&now);
    char line[512];
    int len = sprintf_s(line, sizeof(line), "%04d-%02d-%02d %02d:%02d:%02d  Layer: %s\r\n", now.wYear, now.wMonth,
        now.wDay, now.wHour, now.wMinute, now.wSecond, text);
    DWORD written;
    if (len > 0) WriteFile(file, line, (DWORD)len, &written, NULL);
    CloseHandle(file);
}

/* ── The app: its shared memory, and whether it still runs ───────────────────────────── */

static void DropApp(void)
{
    if (g_shared) UnmapViewOfFile((LPCVOID)g_shared);
    if (g_mapping) CloseHandle(g_mapping);
    if (g_app) CloseHandle(g_app);
    g_shared = NULL;
    g_mapping = NULL;
    g_app = NULL;
    g_appPid = 0;
}

/* The shared memory while the app runs, else NULL (then everything passes). */
static volatile NccShared* App(DWORD now)
{
    if (g_appChecked && (DWORD)(now - g_lastAppCheck) < APP_CHECK_MS)
    {
        return g_shared;
    }
    g_appChecked = 1;
    g_lastAppCheck = now;

    if (g_shared)
    {
        uint32_t pid = g_shared->appPid;
        int alive = g_app && pid == g_appPid && WaitForSingleObject(g_app, 0) == WAIT_TIMEOUT;
        if (alive) return g_shared;
        if (pid != 0 && pid != g_appPid)
        {
            /* The app restarted and took over the same memory. */
            if (g_app) CloseHandle(g_app);
            g_app = OpenProcess(SYNCHRONIZE, FALSE, pid);
            g_appPid = pid;
            if (g_app) return g_shared;
        }
        DropApp();
        LogLine("the app went away: everything passes");
        return NULL;
    }

    g_mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, NCC_SHARED_NAME);
    if (!g_mapping) return NULL;
    g_shared = (volatile NccShared*)MapViewOfFile(g_mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, NCC_SHARED_SIZE);
    if (!g_shared || g_shared->magic != NCC_SHARED_MAGIC || g_shared->version != NCC_SHARED_VERSION)
    {
        DropApp();
        return NULL;
    }
    g_appPid = g_shared->appPid;
    g_app = g_appPid ? OpenProcess(SYNCHRONIZE, FALSE, g_appPid) : NULL;
    if (!g_app)
    {
        DropApp();
        return NULL;
    }
    g_shared->layerPid = GetCurrentProcessId();
    g_shared->hooked = g_hookResult;
    g_shared->trailHead = -1;
    g_shared->trailCount = 0;
    ncc_filter_reset(&g_filter);
    LogLine("connected to the app");
    return g_shared;
}

/* ── The filter on MSFS's mouse packets ──────────────────────────────────────────────── */

static void PushTrail(volatile NccShared* s, uint32_t t, int pass)
{
    int head = s->trailHead;
    int next = (head + 1) % NCC_TRAIL_SIZE;
    if (next < 0) next = 0;
    s->trail[next].x = g_filter.dotX;
    s->trail[next].y = g_filter.dotY;
    s->trail[next].passed = pass;
    s->trail[next].t = t;
    s->trailHead = next;
    if (s->trailCount < NCC_TRAIL_SIZE) s->trailCount = s->trailCount + 1;
}

/* Returns what GetRawInputData should return for this packet. */
static UINT FilterMouse(HRAWINPUT handle, RAWINPUT* input, UINT result)
{
    RAWMOUSE* mouse = &input->data.mouse;
    USHORT buttons = mouse->usButtonFlags;

    /* Software-made movement (no device), absolute movement (tablets, remote desktop): pass. */
    if (input->header.hDevice == NULL || (mouse->usFlags & MOUSE_MOVE_ABSOLUTE)) return result;

    DWORD now = NowMs();
    volatile NccShared* s = App(now);
    if (!s) return result;
    s->vrSession = g_vrSession;
    if (InterlockedExchange(&g_resetFilter, 0)) ncc_filter_reset(&g_filter);
    if (!s->enabled || !g_vrSession) return result;

    /* MSFS may read the same packet twice: decide once. */
    LONG outX = mouse->lLastX, outY = mouse->lLastY;
    int pass;
    if (handle == g_lastPacket)
    {
        pass = g_lastPass;
        outX = g_lastOutX;
        outY = g_lastOutY;
    }
    else
    {
        if (buttons & (RI_MOUSE_BUTTON_1_DOWN | RI_MOUSE_BUTTON_2_DOWN | RI_MOUSE_BUTTON_3_DOWN |
                       RI_MOUSE_BUTTON_4_DOWN | RI_MOUSE_BUTTON_5_DOWN))
        {
            ncc_filter_button(&g_filter, 1);
        }
        if (buttons & (RI_MOUSE_BUTTON_1_UP | RI_MOUSE_BUTTON_2_UP | RI_MOUSE_BUTTON_3_UP |
                       RI_MOUSE_BUTTON_4_UP | RI_MOUSE_BUTTON_5_UP))
        {
            ncc_filter_button(&g_filter, 0);
        }

        if (mouse->lLastX == 0 && mouse->lLastY == 0)
        {
            pass = 1; /* a click or the wheel alone */
        }
        else
        {
            int calibrating = s->calibrating;
            if (calibrating && !g_lastCalibrating) g_filter.peak = 0;
            g_lastCalibrating = calibrating;

            NccFilterSettings settings;
            settings.radiusPx = s->radiusPx;
            settings.hideAfterMs = s->hideAfterMs;
            settings.recentreMs = s->recentreMs;
            settings.passWhileButtonHeld = s->passWhileButtonHeld;
            settings.adaptive = s->adaptive;
            settings.smoothingPct = s->smoothingPct;
            pass = ncc_filter_move(&g_filter, &settings, now, mouse->lLastX, mouse->lLastY);
            outX = g_filter.outX;
            outY = g_filter.outY;
            s->radiusNow = g_filter.radiusNow;

            if (pass) s->passed = s->passed + 1;
            else s->blocked = s->blocked + 1;
            s->following = g_filter.following;
            s->lastPacketTick = now;
            if (calibrating) s->calibrationPeak = g_filter.peak;
            PushTrail(s, now, pass);
        }
        g_lastPacket = handle;
        g_lastPass = pass;
        g_lastOutX = outX;
        g_lastOutY = outY;
    }

    /* Held back: no movement. Passed: what the filter sends (smoothed when that is on). */
    mouse->lLastX = pass ? outX : 0;
    mouse->lLastY = pass ? outY : 0;
    return result;
}

/* Windows' own GetRawInputData (user32), for the re-entry guard. */
static GetRawInputDataFn g_user32GetRawInputData;
/* This thread is inside the hook already. */
static __declspec(thread) int t_inHook;

static UINT WINAPI HookGetRawInputData(HRAWINPUT handle, UINT command, LPVOID data, PUINT size, UINT headerSize)
{
    /* Never call ourselves: entered again (a hook that leads back here), go to Windows directly. */
    if (t_inHook) return g_user32GetRawInputData(handle, command, data, size, headerSize);
    t_inHook = 1;
    UINT result = g_realGetRawInputData(handle, command, data, size, headerSize);
    t_inHook = 0;
    if (command != RID_INPUT || data == NULL || result == (UINT)-1) return result;
    if (result < sizeof(RAWINPUTHEADER) + sizeof(RAWMOUSE)) return result;
    RAWINPUT* input = (RAWINPUT*)data;
    if (input->header.dwType != RIM_TYPEMOUSE) return result;
    return FilterMouse(handle, input, result);
}

/* ── The hook: MSFS's import of GetRawInputData ─────────────────────────────────────── */

/* Points the module's import of user32!GetRawInputData at ours. 1 when done. */
static int PatchImport(HMODULE module, FARPROC real)
{
    BYTE* base = (BYTE*)module;
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    IMAGE_NT_HEADERS* nt = (IMAGE_NT_HEADERS*)(base + dos->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (dir.VirtualAddress == 0) return 0;

    for (IMAGE_IMPORT_DESCRIPTOR* imp = (IMAGE_IMPORT_DESCRIPTOR*)(base + dir.VirtualAddress); imp->Name; imp++)
    {
        if (_stricmp((const char*)(base + imp->Name), "user32.dll") != 0) continue;
        IMAGE_THUNK_DATA* thunk = (IMAGE_THUNK_DATA*)(base + imp->FirstThunk);
        IMAGE_THUNK_DATA* names = imp->OriginalFirstThunk ? (IMAGE_THUNK_DATA*)(base + imp->OriginalFirstThunk) : NULL;
        for (int i = 0; thunk[i].u1.Function; i++)
        {
            int match = thunk[i].u1.Function == (ULONG_PTR)real;
            if (!match && names && !IMAGE_SNAP_BY_ORDINAL(names[i].u1.Ordinal))
            {
                IMAGE_IMPORT_BY_NAME* byName = (IMAGE_IMPORT_BY_NAME*)(base + names[i].u1.AddressOfData);
                match = strcmp((const char*)byName->Name, "GetRawInputData") == 0;
            }
            if (!match) continue;

            ULONG_PTR current = thunk[i].u1.Function;
            if (current == (ULONG_PTR)HookGetRawInputData)
            {
                /* Already ours: never take our own hook for the function it wraps. */
                g_realGetRawInputData = (GetRawInputDataFn)real;
                return 1;
            }
            DWORD old;
            if (!VirtualProtect(&thunk[i].u1.Function, sizeof(ULONG_PTR), PAGE_READWRITE, &old)) return -1;
            /* Windows' function, or another tool's hook in front of it: we call what was there. */
            g_realGetRawInputData = (GetRawInputDataFn)current;
            thunk[i].u1.Function = (ULONG_PTR)HookGetRawInputData;
            VirtualProtect(&thunk[i].u1.Function, sizeof(ULONG_PTR), old, &old);
            return 1;
        }
    }
    return 0;
}

static int IsTheSim(void)
{
    char path[MAX_PATH];
    DWORD n = GetModuleFileNameA(NULL, path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return 0;
    const char* name = strrchr(path, '\\');
    name = name ? name + 1 : path;
    return _stricmp(name, "FlightSimulator2024.exe") == 0 || _stricmp(name, "FlightSimulator.exe") == 0;
}

static void InstallHook(void)
{
    if (InterlockedExchange(&g_hookTried, 1)) return;
    if (!IsTheSim()) return;
    HMODULE user32 = GetModuleHandleA("user32.dll");
    FARPROC real = user32 ? GetProcAddress(user32, "GetRawInputData") : NULL;
    if (!real) return;
    g_user32GetRawInputData = (GetRawInputDataFn)real;

    /*
     * Pin this DLL in MSFS before the hook goes in: the OpenXR loader loads and unloads layers
     * more than once, and MSFS's import must never point into an unloaded copy. Pinned, it stays
     * until MSFS exits, and a later load is this same copy (the hook is in already).
     */
    HMODULE self;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            (LPCWSTR)(void*)HookGetRawInputData, &self))
    {
        g_hookResult = -1;
        LogLine("could not stay loaded in MSFS: not filtering");
        return;
    }
    int done = PatchImport(GetModuleHandleA(NULL), real);
    g_hookResult = done;
    char text[160];
    sprintf_s(text, sizeof(text), "loaded into MSFS (pid %lu): %s", GetCurrentProcessId(),
        done == 1 ? "the mouse is filtered here" : done == 0 ? "GetRawInputData not found in its imports" : "could not patch its imports");
    LogLine(text);
}

/* ── OpenXR: pass everything through, noting when the VR session runs ───────────────── */

static void SetVrSession(LONG on)
{
    if (InterlockedExchange(&g_vrSession, on) == on) return;
    if (!on) InterlockedExchange(&g_resetFilter, 1);
    LogLine(on ? "MSFS started its VR session: filtering" : "MSFS ended its VR session: everything passes");
}

static XrResult XRAPI_CALL LayerBeginSession(XrSession session, const XrSessionBeginInfo* beginInfo)
{
    XrResult result = g_nextBeginSession(session, beginInfo);
    if (XR_SUCCEEDED(result)) SetVrSession(1);
    return result;
}

static XrResult XRAPI_CALL LayerEndSession(XrSession session)
{
    SetVrSession(0);
    return g_nextEndSession(session);
}

static XrResult XRAPI_CALL LayerDestroySession(XrSession session)
{
    SetVrSession(0);
    return g_nextDestroySession(session);
}

static XrResult XRAPI_CALL LayerGetInstanceProcAddr(XrInstance instance, const char* name, PFN_xrVoidFunction* function)
{
    if (name && strcmp(name, "xrGetInstanceProcAddr") == 0)
    {
        *function = (PFN_xrVoidFunction)LayerGetInstanceProcAddr;
        return XR_SUCCESS;
    }
    if (!g_nextGetInstanceProcAddr) return XR_ERROR_HANDLE_INVALID;
    XrResult result = g_nextGetInstanceProcAddr(instance, name, function);
    /* In MSFS (the hook is in), wrap the session's start and end; nothing else, nowhere else. */
    if (result != XR_SUCCESS || !name || !function || !*function || g_hookResult != 1) return result;
    if (strcmp(name, "xrBeginSession") == 0)
    {
        g_nextBeginSession = (PFN_xrBeginSession)*function;
        *function = (PFN_xrVoidFunction)LayerBeginSession;
    }
    else if (strcmp(name, "xrEndSession") == 0)
    {
        g_nextEndSession = (PFN_xrEndSession)*function;
        *function = (PFN_xrVoidFunction)LayerEndSession;
    }
    else if (strcmp(name, "xrDestroySession") == 0)
    {
        g_nextDestroySession = (PFN_xrDestroySession)*function;
        *function = (PFN_xrVoidFunction)LayerDestroySession;
    }
    return result;
}

static XrResult XRAPI_CALL LayerCreateApiLayerInstance(const XrInstanceCreateInfo* info,
    const XrApiLayerCreateInfo* layerInfo, XrInstance* instance)
{
    if (!layerInfo || !layerInfo->nextInfo) return XR_ERROR_INITIALIZATION_FAILED;
    g_nextGetInstanceProcAddr = layerInfo->nextInfo->nextGetInstanceProcAddr;
    XrApiLayerCreateInfo nextLayerInfo = *layerInfo;
    nextLayerInfo.nextInfo = layerInfo->nextInfo->next;
    return layerInfo->nextInfo->nextCreateApiLayerInstance(info, &nextLayerInfo, instance);
}

__declspec(dllexport) XrResult XRAPI_CALL xrNegotiateLoaderApiLayerInterface(const XrNegotiateLoaderInfo* loaderInfo,
    const char* layerName, XrNegotiateApiLayerRequest* request)
{
    (void)layerName;
    if (!loaderInfo || !request || loaderInfo->structType != XR_LOADER_INTERFACE_STRUCT_LOADER_INFO ||
        loaderInfo->structVersion != XR_LOADER_INFO_STRUCT_VERSION || loaderInfo->structSize != sizeof(XrNegotiateLoaderInfo) ||
        request->structType != XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST ||
        request->structVersion != XR_API_LAYER_INFO_STRUCT_VERSION || request->structSize != sizeof(XrNegotiateApiLayerRequest) ||
        loaderInfo->minInterfaceVersion > XR_CURRENT_LOADER_API_LAYER_VERSION ||
        loaderInfo->maxInterfaceVersion < XR_CURRENT_LOADER_API_LAYER_VERSION)
    {
        return XR_ERROR_INITIALIZATION_FAILED;
    }
    request->layerInterfaceVersion = XR_CURRENT_LOADER_API_LAYER_VERSION;
    /* No newer than the loader knows (MSFS ships its own). */
    request->layerApiVersion = loaderInfo->maxApiVersion < XR_CURRENT_API_VERSION ? loaderInfo->maxApiVersion : XR_CURRENT_API_VERSION;
    request->getInstanceProcAddr = LayerGetInstanceProcAddr;
    request->createApiLayerInstance = LayerCreateApiLayerInstance;
    InstallHook();
    return XR_SUCCESS;
}
