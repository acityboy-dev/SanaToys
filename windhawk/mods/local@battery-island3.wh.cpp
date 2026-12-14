// ==WindhawkMod==
// @id              battery-island3
// @name            Battery Island
// @description     A pill island left of the taskbar dock showing wireless device battery as donut gauges, expanding on hover
// @version         0.11.23
// @author          sana
// @include         explorer.exe
// @compilerOptions -lole32 -ldwmapi -lgdi32 -luser32 -lgdiplus -lshell32 -lruntimeobject -luuid -ldxguid -lwindowsapp -lwindowscodecs -lshlwapi -lksuser -lwinmm
// ==/WindhawkMod==

// ==WindhawkModReadme==
/*
# Battery Island

Shows the battery level of wireless devices as donut gauges in a small pill that
sits just outside the left edge of the taskbar dock. Hovering expands it upward
into a list with names, levels and charging state.

This is a **tool mod**: it runs in its own windhawk.exe process and never
injects into explorer, so a fault here cannot take the shell down.

Data comes from the BatteryTray collector, which writes
`C:\ProgramData\BatteryTray\status.txt` (Razer HID + Sony INZONE HCI). The mod
only reads that file and talks to no hardware.
*/
// ==/WindhawkModReadme==

// ==WindhawkModSettings==
/*
- DockLeft: 450
  $name: (Dock mode) Dock box left edge
  $description: Only used when Position mode = dock. Screen x of the styled dock box; the island is placed left of it.
- DockTop: 1387
  $name: (Dock mode) Dock box top edge
- DockBottom: 1435
  $name: (Dock mode) Dock box bottom edge
- Gap: 8
  $name: (Dock mode) Gap between island and dock
- PositionMode: dock
  $name: Position mode
  $description: >-
    dock = left of the taskbar dock box (DockLeft/Top/Bottom). free = an
    absolute position anywhere on any monitor (FreeX/FreeY); the island can
    also be dragged there with the mouse.
  $options:
  - dock: Next to the taskbar dock
  - free: Free position (any monitor)
- FreeAnchor: bottom-right
  $name: Free position anchor
  $description: >-
    bottom-right = FreeX / FreeY are margins from the right and bottom edges of
    the anchor monitor, so the island stays in the corner whatever its width.
    top-left = FreeX / FreeY are the virtual-screen coordinates of the top-left corner.
  $options:
  - bottom-right: Bottom-right of the anchor monitor (margins)
  - top-left: Absolute top-left (virtual-screen px)
- FreeMonitor: DEF2700
  $name: Anchor monitor (part of its hardware ID such as DEF2700, or a device name like DISPLAY2; empty = primary)
- FreeX: 8
  $name: Free position X (margin from the right edge, or absolute x)
- FreeY: 8
  $name: Free position Y (margin from the bottom edge, or absolute y)
- FreeHeight: 48
  $name: Pill height in free mode
- DragToMove: true
  $name: Drag to move (free mode)
  $description: Hold the left button on the pill and drag; the spot is remembered.
- SnapDistance: 24
  $name: Snap to screen edges within (px, free mode)
  $description: Dropping the island this close to an edge of the monitor's work area aligns it to that edge with the snap margin. 0 turns snapping off.
- SnapMargin: 8
  $name: Snap margin (px)
  $description: Distance kept from the edge after a snap - the same 8px the flyout keeps from the screen edge.
- AudioIsland: true
  $name: Audio island
  $description: Volume ring and output device icon at the right end of the island; hover lists the devices.
- IslandGap: 8
  $name: Gap between the battery and audio sections (px, inside the island)
- AudioExclude: "Chat"
  $name: Output devices to skip (substrings, semicolon separated)
  $description: Matched case-insensitively against the endpoint name. Headset chat endpoints are skipped by default.
- AudioSetComms: false
  $name: Also switch the communications device
- AudioEarbudsKeywords: "Buds;Earbuds"
  $name: Earbuds icon keywords (substrings, semicolon separated)
  $description: Output devices whose name contains one of these get the wireless-earbuds icon.
- AudioHeadsetKeywords: "Headset;Barracuda"
  $name: Headset icon keywords (substrings, semicolon separated)
- AudioSwitchSound: 'C:\Windows\Media\Windows Background.wav'
  $name: Sound played on the new device after switching (.wav path; empty = none)
  $description: Devices matching these get the headset icon; anything else falls back to the speaker.
- MediaIsland: true
  $name: Media island (Fluent Media Player port, left end)
- MediaGap: 8
  $name: Gap between the media and lock sections (px, inside the island)
- MediaTextMaxWidth: 180
  $name: Media text area max width (px)
- MediaVisualizer: true
  $name: Media visualizer bars
- MediaVizGainDb: 12
  $name: Media visualizer gain (dB added before the 60 dB mapping)
- MediaBrowserArtFilter: false
  $name: Hide suspect browser album art (original mod behaviour, off = show art as Windows reports it)
- LockIsland: true
  $name: Lock island
  $description: Num / Caps / Scroll Lock as three small bullets at the left end of the island.
- LockGap: 8
  $name: Gap between the lock and battery sections (px, inside the island)
- IslandPadLeft: 0
  $name: Extra padding at the left end of the island (px)
  $description: Space added before the first section, on top of the sections' own margins.
- IslandPadRight: 0
  $name: Extra padding at the right end of the island (px)
- CollapsedWidth: 138
  $name: Collapsed width
- ExpandedWidth: 240
  $name: Expanded width
- ExpandedHeight: 150
  $name: Expanded height
- PollSeconds: 3
  $name: Poll interval (seconds)
- TintColor: "F2F2F2"
  $name: Acrylic tint (RRGGBB)
- TintAlpha: 96
  $name: Acrylic tint alpha
- BlurAmount: 6
  $name: Blur amount
  $description: Gaussian standard deviation; Windhawk uses 6 on the taskbar
- Saturation: 180
  $name: Saturation percent applied before the blur
*/
// ==/WindhawkModSettings==

#include <windows.h>
#include <windowsx.h>
#include <dwmapi.h>
#include <mmdeviceapi.h>
#include <endpointvolume.h>
#include <audioclient.h>
#include <mmsystem.h>
#include <functiondiscoverykeys_devpkey.h>

// The WinRT ABI headers must come before GDI+: both declare Point, Size and
// Rect at global scope, and pulling GDI+ in first makes the composition
// headers fail to compile.
#include <roapi.h>
#include <winstring.h>
#include <dispatcherqueue.h>
#include <d2d1effects.h>
#include <d2d1.h>
#include <dwrite.h>

#include <gdiplus.h>

#include <climits>
#include <cmath>
#include <string>
#include <thread>
#include <vector>

using namespace Gdiplus;

// ---------------------------------------------------------------- win32 bits
//
// Neither of these is in the public SDK headers. CreateWindowInBand puts the
// window in the same z-order band as shell surfaces, which is what keeps it
// visible next to the taskbar instead of behind it; the accent policy is how a
// plain layered window gets the system acrylic blur.

typedef enum _WINDOWCOMPOSITIONATTRIB { WCA_ACCENT_POLICY = 19 } WINDOWCOMPOSITIONATTRIB;
typedef enum _ACCENT_STATE {
    ACCENT_DISABLED = 0,
    ACCENT_ENABLE_BLURBEHIND = 3,
    ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
} ACCENT_STATE;
typedef struct _ACCENT_POLICY {
    ACCENT_STATE AccentState;
    DWORD AccentFlags;
    DWORD GradientColor;   // AABBGGRR
    DWORD AnimationId;
} ACCENT_POLICY;
typedef struct _WINDOWCOMPOSITIONATTRIBDATA {
    WINDOWCOMPOSITIONATTRIB Attribute;
    PVOID Data;
    SIZE_T SizeOfData;
} WINDOWCOMPOSITIONATTRIBDATA;
typedef BOOL(WINAPI* pSetWindowCompositionAttribute)(HWND, WINDOWCOMPOSITIONATTRIBDATA*);

#define ZBID_IMMERSIVE_NOTIFICATION 6
typedef HWND(WINAPI* pCreateWindowInBand)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int,
                                          HWND, HMENU, HINSTANCE, LPVOID, DWORD);

// Windhawk's log is only visible in its UI; a file makes headless iteration
// possible.
static void FileLog(PCWSTR format, ...) {
    wchar_t body[1000];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(body, _countof(body), _TRUNCATE, format, args);
    va_end(args);
    SYSTEMTIME st;
    GetLocalTime(&st);
    wchar_t line[1024];
    _snwprintf_s(line, _countof(line), _TRUNCATE, L"%02d-%02d %02d:%02d:%02d.%03d %s", st.wMonth, st.wDay,
                 st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, body);
    HANDLE h = CreateFileW(L"C:\\ProgramData\\BatteryTray\\island3.log",
                           FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    char utf8[2048];
    int len = WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8) - 2, nullptr, nullptr);
    if (len > 1) {
        utf8[len - 1] = '\r';
        utf8[len] = '\n';
        DWORD written = 0;
        SetFilePointer(h, 0, nullptr, FILE_END);
        WriteFile(h, utf8, len + 1, &written, nullptr);
    }
    CloseHandle(h);
}

// ---------------------------------------------------------------- settings

struct Settings {
    int dockLeft = 450, dockTop = 1387, dockBottom = 1435, gap = 8;
    bool freeMode = false;
    int freeX = 8, freeY = 8, freeH = 48;
    bool freeAnchorBR = true;
    // bottom-right anchor only: FreeX is the margin from the monitor's LEFT
    // edge instead (set by dropping the island on the left half), so a
    // growing pill extends to the right rather than off the monitor.
    bool freeFromLeft = false;
    std::wstring freeMonitor = L"DEF2700";
    bool dragToMove = true;
    int snapDistance = 24;
    int snapMargin = 8;
    bool audioIsland = true;
    int islandGap = 8;
    std::wstring audioExclude = L"Chat";
    bool audioSetComms = false;
    std::wstring audioEarbudsKeywords = L"Buds;Earbuds";
    std::wstring audioHeadsetKeywords = L"Headset;Barracuda";
    std::wstring audioSwitchSound = L"C:\Windows\Media\Windows Background.wav";
    bool lockIsland = true;
    int lockGap = 8;
    bool mediaIsland = true;
    int mediaGap = 8;
    int mediaTextMaxW = 180;
    bool mediaViz = true;
    bool mediaArtFilter = false;
    int mediaVizGainDb = 12;
    int islandPadLeft = 0;
    int islandPadRight = 0;
    int collapsedW = 138, expandedW = 240, expandedH = 150;
    int pollSeconds = 3;
    // Composition tint, split out because the blur chain wants the channels.
    int tintR = 242, tintG = 242, tintB = 242, tintA = 96;
    float blurAmount = 6.0f;
    float saturation = 1.8f;
};
static Settings g_settings;

static void LoadSettings() {
    g_settings.dockLeft = Wh_GetIntSetting(L"DockLeft");
    g_settings.dockTop = Wh_GetIntSetting(L"DockTop");
    g_settings.dockBottom = Wh_GetIntSetting(L"DockBottom");
    g_settings.gap = Wh_GetIntSetting(L"Gap");

    PCWSTR mode = Wh_GetStringSetting(L"PositionMode");
    g_settings.freeMode = mode && _wcsicmp(mode, L"free") == 0;
    Wh_FreeStringSetting(mode);
    g_settings.freeX = Wh_GetIntSetting(L"FreeX");
    g_settings.freeY = Wh_GetIntSetting(L"FreeY");
    g_settings.freeH = Wh_GetIntSetting(L"FreeHeight");
    if (g_settings.freeH < 24) g_settings.freeH = 48;
    PCWSTR anchor = Wh_GetStringSetting(L"FreeAnchor");
    g_settings.freeAnchorBR = !(anchor && _wcsicmp(anchor, L"top-left") == 0);
    Wh_FreeStringSetting(anchor);
    PCWSTR monitor = Wh_GetStringSetting(L"FreeMonitor");
    g_settings.freeMonitor = monitor ? monitor : L"";
    Wh_FreeStringSetting(monitor);
    g_settings.dragToMove = Wh_GetIntSetting(L"DragToMove") != 0;
    g_settings.snapDistance = Wh_GetIntSetting(L"SnapDistance");
    if (g_settings.snapDistance < 0) g_settings.snapDistance = 0;
    g_settings.snapMargin = Wh_GetIntSetting(L"SnapMargin");
    if (g_settings.snapMargin < 0) g_settings.snapMargin = 8;
    g_settings.audioIsland = Wh_GetIntSetting(L"AudioIsland") != 0;
    g_settings.islandGap = Wh_GetIntSetting(L"IslandGap");
    if (g_settings.islandGap < 0) g_settings.islandGap = 8;
    PCWSTR exclude = Wh_GetStringSetting(L"AudioExclude");
    g_settings.audioExclude = exclude ? exclude : L"";
    Wh_FreeStringSetting(exclude);
    g_settings.audioSetComms = Wh_GetIntSetting(L"AudioSetComms") != 0;
    PCWSTR earbuds = Wh_GetStringSetting(L"AudioEarbudsKeywords");
    g_settings.audioEarbudsKeywords = earbuds ? earbuds : L"";
    Wh_FreeStringSetting(earbuds);
    PCWSTR headset = Wh_GetStringSetting(L"AudioHeadsetKeywords");
    g_settings.audioHeadsetKeywords = headset ? headset : L"";
    PCWSTR sound = Wh_GetStringSetting(L"AudioSwitchSound");
    g_settings.audioSwitchSound = sound ? sound : L"";
    Wh_FreeStringSetting(sound);
    Wh_FreeStringSetting(headset);
    g_settings.mediaIsland = Wh_GetIntSetting(L"MediaIsland") != 0;
    g_settings.mediaGap = Wh_GetIntSetting(L"MediaGap");
    if (g_settings.mediaGap < 0) g_settings.mediaGap = 8;
    g_settings.mediaTextMaxW = Wh_GetIntSetting(L"MediaTextMaxWidth");
    if (g_settings.mediaTextMaxW <= 0) g_settings.mediaTextMaxW = 180;
    g_settings.mediaViz = Wh_GetIntSetting(L"MediaVisualizer") != 0;
    g_settings.mediaArtFilter = Wh_GetIntSetting(L"MediaBrowserArtFilter") != 0;
    g_settings.mediaVizGainDb = Wh_GetIntSetting(L"MediaVizGainDb");
    g_settings.lockIsland = Wh_GetIntSetting(L"LockIsland") != 0;
    g_settings.lockGap = Wh_GetIntSetting(L"LockGap");
    if (g_settings.lockGap < 0) g_settings.lockGap = 8;
    g_settings.islandPadLeft = Wh_GetIntSetting(L"IslandPadLeft");
    if (g_settings.islandPadLeft < 0) g_settings.islandPadLeft = 0;
    g_settings.islandPadRight = Wh_GetIntSetting(L"IslandPadRight");
    if (g_settings.islandPadRight < 0) g_settings.islandPadRight = 0;

    // A position dragged into place wins over the stored setting - until the
    // setting itself is edited, which is the signal to go back to it.
    g_settings.freeFromLeft = false;
    if (g_settings.freeMode) {
        const int kUnset = INT_MIN;
        int baseX = Wh_GetIntValue(L"FreeXBase", kUnset);
        int baseY = Wh_GetIntValue(L"FreeYBase", kUnset);
        int dragX = Wh_GetIntValue(L"FreeXDrag", kUnset);
        int dragY = Wh_GetIntValue(L"FreeYDrag", kUnset);
        if (baseX == g_settings.freeX && baseY == g_settings.freeY &&
            dragX != kUnset && dragY != kUnset) {
            g_settings.freeX = dragX;
            g_settings.freeY = dragY;
            g_settings.freeFromLeft = Wh_GetIntValue(L"FreeFromLeftDrag", 0) != 0;
            WCHAR device[256] = {};
            if (Wh_GetStringValue(L"FreeMonitorDrag", device, 256) > 0 && device[0]) {
                g_settings.freeMonitor = device;
            }
        }
    }
    g_settings.collapsedW = Wh_GetIntSetting(L"CollapsedWidth");
    g_settings.expandedW = Wh_GetIntSetting(L"ExpandedWidth");
    g_settings.expandedH = Wh_GetIntSetting(L"ExpandedHeight");
    g_settings.pollSeconds = Wh_GetIntSetting(L"PollSeconds");
    if (g_settings.pollSeconds < 1) g_settings.pollSeconds = 3;

    unsigned rgb = 0xF2F2F2;
    PCWSTR tintText = Wh_GetStringSetting(L"TintColor");
    if (tintText && *tintText) swscanf(tintText, L"%x", &rgb);
    Wh_FreeStringSetting(tintText);

    g_settings.tintR = (int)((rgb >> 16) & 0xFF);
    g_settings.tintG = (int)((rgb >> 8) & 0xFF);
    g_settings.tintB = (int)(rgb & 0xFF);
    g_settings.tintA = Wh_GetIntSetting(L"TintAlpha") & 0xFF;

    int blur = Wh_GetIntSetting(L"BlurAmount");
    g_settings.blurAmount = blur > 0 ? (float)blur : 6.0f;
    int saturation = Wh_GetIntSetting(L"Saturation");
    g_settings.saturation = saturation > 0 ? saturation / 100.0f : 1.8f;
}

// ---------------------------------------------------------------- blur
//
// WindhawkBlur-equivalent backdrop, drawn by Windows.UI.Composition in a
// companion window that sits directly behind each surface.
//
// Why a companion window: a window can be layered (per-pixel alpha GDI content)
// or composition-backed, never both. So the content stays in the layered
// window and the glass lives in a second window pinned underneath it.
//
// Why not DWM: its accent blur is a fixed recipe and its rounding stops at
// about 8px. This chain is the one Windhawk uses - an UNBLURRED backdrop
// sample, saturation, then a Gaussian blur whose amount is ours to choose -
// clipped to a rounded rectangle of any radius, with an antialiased edge.
//
// The MinGW headers only declare ICompositor v1, so every interface below is
// called through its vtable. The GUIDs and slot numbers were extracted from
// C:\Windows\System32\WinMetadata\Windows.UI.winmd; the two interop interfaces
// are absent from metadata and were confirmed by QueryInterface probing.


#ifndef WS_EX_NOREDIRECTIONBITMAP
#define WS_EX_NOREDIRECTIONBITMAP 0x00200000L
#endif

struct AbiColor { BYTE A, R, G, B; };
struct AbiVector2 { float X, Y; };
struct AbiVector3 { float X, Y, Z; };

template <typename Fn> static Fn Slot(void* o, int i)
{ return reinterpret_cast<Fn>((*reinterpret_cast<void***>(o))[i]); }
static HRESULT QI(void* o, REFIID iid, void** out)
{ return Slot<HRESULT(__stdcall*)(void*, REFIID, void**)>(o, 0)(o, iid, out); }
static void SafeRelease(void*& o)
{ if (o) { Slot<ULONG(__stdcall*)(void*)>(o, 2)(o); o = nullptr; } }

static const GUID IID_IInspectable_       = {0xAF86E2E0,0xB12D,0x4C6A,{0x9C,0x5A,0xD7,0xAA,0x65,0x10,0x1E,0x90}};
static const GUID IID_ICompositor         = {0xB403CA50,0x7F8C,0x4E83,{0x98,0x5F,0xCC,0x45,0x06,0x00,0x36,0xD8}};
static const GUID IID_ICompositor2        = {0x735081DC,0x5E24,0x45DA,{0xA3,0x8F,0xE3,0x2C,0xC3,0x49,0xA9,0xA0}};
static const GUID IID_ICompositor5        = {0x48EA31AD,0x7FCD,0x4076,{0xA7,0x9C,0x90,0xCC,0x4B,0x85,0x2C,0x9B}};
static const GUID IID_ICompositor6        = {0x7A38B2BD,0xCEC8,0x4EEB,{0x83,0x0F,0xD8,0xD0,0x7A,0xED,0xEB,0xC3}};
static const GUID IID_IVisual             = {0x117E202D,0xA859,0x4C89,{0x87,0x3B,0xC2,0xAA,0x56,0x67,0x88,0xE3}};
static const GUID IID_IContainerVisual    = {0x02F6BC74,0xED20,0x4773,{0xAF,0xE6,0xD4,0x9B,0x4A,0x93,0xDB,0x32}};
static const GUID IID_IVisualCollection   = {0x8B745505,0xFD3E,0x4A98,{0x84,0xA8,0xE9,0x49,0x46,0x8C,0x6B,0xCB}};
static const GUID IID_ISpriteVisual       = {0x08E05581,0x1AD1,0x4F97,{0x97,0x57,0x40,0x2D,0x76,0xE4,0x23,0x3B}};
static const GUID IID_IRoundedRectGeom    = {0x8770C822,0x1D50,0x4B8B,{0xB0,0x13,0x7C,0x9A,0x0E,0x46,0x93,0x5F}};
static const GUID IID_ICompositionTarget  = {0xA1BEA8BA,0xD726,0x4663,{0x81,0x29,0x6B,0x5E,0x79,0x27,0xFF,0xA6}};
static const GUID IID_IEffectFactory      = {0xBE5624AF,0xBA7E,0x4510,{0x98,0x50,0x41,0xC0,0xB4,0xFF,0x74,0xDF}};
static const GUID IID_IEffectBrush        = {0xBF7F795E,0x83CC,0x44BF,{0xA4,0x47,0x3E,0x3C,0x07,0x17,0x89,0xEC}};
static const GUID IID_IEffectSourceParamFactory = {0xB3D9F276,0xABA3,0x4724,{0xAC,0xF3,0xD0,0x39,0x74,0x64,0xDB,0x1C}};
static const GUID IID_IGraphicsEffect     = {0xCB51C0CE,0x8FE6,0x4636,{0xB2,0x02,0x86,0x1F,0xAA,0x07,0xD8,0xF3}};
static const GUID IID_IGraphicsEffectSource= {0x2D8F9DDC,0x4339,0x4EB9,{0x92,0x16,0xF9,0xDE,0xB7,0x56,0x58,0xA2}};
static const GUID IID_IPropertyValue      = {0x4BD682DD,0x7554,0x40E9,{0x9A,0x9B,0x82,0x65,0x4E,0xDE,0x7E,0x62}};
static const GUID IID_IPropertyValueStatics = {0x629BDBC8,0xD932,0x4FF4,{0x96,0xB9,0x8D,0x96,0xC5,0xC1,0xE8,0x58}};
static const GUID IID_ICompositorDesktopInterop = {0x29E691FA,0x4567,0x4DCA,{0xB3,0x19,0xD0,0xF2,0x07,0xEB,0x68,0x07}};
static const GUID IID_IGraphicsEffectD2D1Interop = {0x2FC57384,0xA068,0x44D7,{0xA3,0x31,0x30,0x98,0x2F,0xCF,0x71,0x77}};

enum {
    Compositor_CreateColorBrushWithColor = 8,
    Compositor_CreateEffectFactory       = 11,
    Compositor_CreateSpriteVisual        = 22,
    Compositor2_CreateBackdropBrush      = 8,
    Compositor5_CreateRoundedRectGeom    = 20,
    Compositor6_CreateGeometricClipWith  = 7,
    EffectFactory_CreateBrush            = 6,
    EffectBrush_SetSourceParameter       = 7,
    EffectSourceParamFactory_Create      = 6,
    PropertyValueStatics_CreateUInt32    = 11,
    PropertyValueStatics_CreateSingle    = 14,
    Visual_put_Clip                      = 15,
    Visual_put_Offset                    = 21,
    Visual_put_Opacity                   = 23,
    Visual_put_Size                      = 36,
    ContainerVisual_get_Children         = 6,
    VisualCollection_InsertAtTop         = 9,
    SpriteVisual_put_Brush               = 7,
    RoundedRect_put_CornerRadius         = 7,
    RoundedRect_put_Size                 = 11,
    CompositionTarget_put_Root           = 7,
    DesktopInterop_CreateDesktopWindowTarget = 3,
};

static void* g_compositorInspectable = nullptr;
static void* g_comp = nullptr;
static void* g_comp5 = nullptr;
static void* g_comp6 = nullptr;
static void* g_desktopInterop = nullptr;
static bool g_compositorReady = false;

static bool EnsureCompositor() {
    if (g_compositorReady) return true;

    RoInitialize(RO_INIT_SINGLETHREADED);

    // A compositor needs a dispatcher queue on the calling thread.
    if (HMODULE coreMessaging = LoadLibraryW(L"CoreMessaging.dll")) {
        auto createController = (HRESULT(WINAPI*)(DispatcherQueueOptions, void**))
            GetProcAddress(coreMessaging, "CreateDispatcherQueueController");
        if (createController) {
            DispatcherQueueOptions options{sizeof(DispatcherQueueOptions),
                                           DQTYPE_THREAD_CURRENT, DQTAT_COM_STA};
            void* controller = nullptr;
            createController(options, &controller);
        }
    }

    HSTRING className = nullptr;
    WindowsCreateString(L"Windows.UI.Composition.Compositor", 33, &className);
    HRESULT hr = RoActivateInstance(className, (IInspectable**)&g_compositorInspectable);
    WindowsDeleteString(className);
    if (FAILED(hr)) { FileLog(L"compositor activation failed 0x%08X", (unsigned)hr); return false; }

    if (FAILED(QI(g_compositorInspectable, IID_ICompositor, &g_comp)) ||
        FAILED(QI(g_compositorInspectable, IID_ICompositor5, &g_comp5)) ||
        FAILED(QI(g_compositorInspectable, IID_ICompositor6, &g_comp6)) ||
        FAILED(QI(g_compositorInspectable, IID_ICompositorDesktopInterop, &g_desktopInterop))) {
        FileLog(L"compositor interfaces unavailable");
        return false;
    }

    g_compositorReady = true;
    return true;
}
// A minimal IGraphicsEffect / IGraphicsEffectD2D1Interop object, enough to
// describe one D2D effect node with up to four scalar properties and a single
// source. Nodes chain by pointing one node's source at another node, which is
// how the acrylic recipe is built:
//
//     backdrop -> Saturation -> GaussianBlur -> (tint layer on top)
//
// Boosting saturation before the blur is what keeps the result from turning
// into flat grey: averaging colours over a large radius desaturates them, so
// real acrylic compensates the same way.
//
// Win2D normally supplies this plumbing; there is no Win2D here.

// GRAPHICS_EFFECT_PROPERTY_MAPPING
enum { GEPM_UNKNOWN = 0, GEPM_DIRECT = 1 };

struct EffectProp
{
    const wchar_t* name;   // name used by GetNamedPropertyMapping (may be null)
    UINT index;            // D2D property index
    bool isFloat;
    float f;
    UINT32 u;
};

struct D2DEffect
{
    void* vtblGraphicsEffect;   // IGraphicsEffect (IInspectable-based)
    void* vtblInterop;          // IGraphicsEffectD2D1Interop (IUnknown-based)
    LONG refs;
    GUID clsid;
    EffectProp props[4];
    UINT propCount;
    void* source;               // IGraphicsEffectSource: parameter or another node
    bool sourceIsNode;          // true when source points at a D2DEffect's GE vtable
    void* propStatics;          // IPropertyValueStatics (borrowed, not owned)
    const wchar_t* name;        // must be unique within one effect graph
};

static D2DEffect* FromGE(void* p) { return (D2DEffect*)p; }
static D2DEffect* FromInterop(void* p) { return (D2DEffect*)((char*)p - sizeof(void*)); }

static HRESULT EffectQI(D2DEffect* e, REFIID iid, void** out)
{
    if (!out) return E_POINTER;
    if (IsEqualGUID(iid, IID_IUnknown) || IsEqualGUID(iid, IID_IInspectable_) ||
        IsEqualGUID(iid, IID_IGraphicsEffect) || IsEqualGUID(iid, IID_IGraphicsEffectSource))
        *out = &e->vtblGraphicsEffect;
    else if (IsEqualGUID(iid, IID_IGraphicsEffectD2D1Interop))
        *out = &e->vtblInterop;
    else { *out = nullptr; return E_NOINTERFACE; }
    InterlockedIncrement(&e->refs);
    return S_OK;
}

static ULONG __stdcall GE_Release(void* t);

static HRESULT __stdcall GE_QI(void* t, REFIID iid, void** o) { return EffectQI(FromGE(t), iid, o); }
static ULONG __stdcall GE_AddRef(void* t) { return InterlockedIncrement(&FromGE(t)->refs); }
static ULONG __stdcall GE_Release(void* t)
{
    D2DEffect* e = FromGE(t);
    LONG r = InterlockedDecrement(&e->refs);
    if (r == 0)
    {
        if (e->source)
        {
            if (e->sourceIsNode) GE_Release(e->source);
            else SafeRelease(e->source);
        }
        delete e;
    }
    return (ULONG)r;
}
static HRESULT __stdcall GE_GetIids(void*, ULONG* c, IID** ids) { *c = 0; *ids = nullptr; return S_OK; }
static HRESULT __stdcall GE_GetRuntimeClassName(void*, HSTRING* n)
{ return WindowsCreateString(L"WindhawkBlur.Effect", 19, n); }
static HRESULT __stdcall GE_GetTrustLevel(void*, int* l) { *l = 0; return S_OK; }
static HRESULT __stdcall GE_get_Name(void* t, HSTRING* n)
{ const wchar_t* s = FromGE(t)->name; return WindowsCreateString(s, (UINT32)wcslen(s), n); }
static HRESULT __stdcall GE_put_Name(void*, HSTRING) { return S_OK; }

static HRESULT __stdcall IN_QI(void* t, REFIID iid, void** o) { return EffectQI(FromInterop(t), iid, o); }
static ULONG __stdcall IN_AddRef(void* t) { return InterlockedIncrement(&FromInterop(t)->refs); }
static ULONG __stdcall IN_Release(void* t) { return GE_Release(&FromInterop(t)->vtblGraphicsEffect); }

static HRESULT __stdcall IN_GetEffectId(void* t, GUID* id) { *id = FromInterop(t)->clsid; return S_OK; }

static HRESULT __stdcall IN_GetNamedPropertyMapping(void* t, LPCWSTR name, UINT* index, UINT* mapping)
{
    D2DEffect* e = FromInterop(t);
    for (UINT i = 0; i < e->propCount; i++)
    {
        if (e->props[i].name && name && _wcsicmp(name, e->props[i].name) == 0)
        {
            *index = e->props[i].index;
            *mapping = GEPM_DIRECT;
            return S_OK;
        }
    }
    *index = 0; *mapping = GEPM_UNKNOWN;
    return E_INVALIDARG;
}

static HRESULT __stdcall IN_GetPropertyCount(void* t, UINT* c)
{
    // D2D indexes properties densely, so report one past the highest index.
    D2DEffect* e = FromInterop(t);
    UINT highest = 0;
    for (UINT i = 0; i < e->propCount; i++)
        if (e->props[i].index + 1 > highest) highest = e->props[i].index + 1;
    *c = highest;
    return S_OK;
}

static HRESULT __stdcall IN_GetProperty(void* t, UINT index, void** value)
{
    D2DEffect* e = FromInterop(t);
    for (UINT i = 0; i < e->propCount; i++)
    {
        if (e->props[i].index != index) continue;
        void* insp = nullptr;
        HRESULT hr = e->props[i].isFloat
            ? Slot<HRESULT(__stdcall*)(void*, float, void**)>(e->propStatics, PropertyValueStatics_CreateSingle)(
                  e->propStatics, e->props[i].f, &insp)
            : Slot<HRESULT(__stdcall*)(void*, UINT32, void**)>(e->propStatics, PropertyValueStatics_CreateUInt32)(
                  e->propStatics, e->props[i].u, &insp);
        if (FAILED(hr)) return hr;
        hr = QI(insp, IID_IPropertyValue, value);
        SafeRelease(insp);
        return hr;
    }
    return E_INVALIDARG;
}

static HRESULT __stdcall IN_GetSource(void* t, UINT index, void** source)
{
    D2DEffect* e = FromInterop(t);
    if (index != 0 || !e->source) return E_INVALIDARG;
    return QI(e->source, IID_IGraphicsEffectSource, source);
}
static HRESULT __stdcall IN_GetSourceCount(void*, UINT* c) { *c = 1; return S_OK; }

static void* g_geVtbl[] = {
    (void*)GE_QI, (void*)GE_AddRef, (void*)GE_Release,
    (void*)GE_GetIids, (void*)GE_GetRuntimeClassName, (void*)GE_GetTrustLevel,
    (void*)GE_get_Name, (void*)GE_put_Name,
};
static void* g_inVtbl[] = {
    (void*)IN_QI, (void*)IN_AddRef, (void*)IN_Release,
    (void*)IN_GetEffectId, (void*)IN_GetNamedPropertyMapping,
    (void*)IN_GetPropertyCount, (void*)IN_GetProperty,
    (void*)IN_GetSource, (void*)IN_GetSourceCount,
};

static D2DEffect* NewEffect(REFGUID clsid, const wchar_t* name, void* propStatics, void* source, bool sourceIsNode)
{
    D2DEffect* e = new D2DEffect();
    e->vtblGraphicsEffect = g_geVtbl;
    e->vtblInterop = g_inVtbl;
    e->refs = 1;
    e->clsid = clsid;
    e->propCount = 0;
    e->source = source;
    e->sourceIsNode = sourceIsNode;
    e->propStatics = propStatics;
    e->name = name;
    return e;
}

static void AddFloatProp(D2DEffect* e, const wchar_t* name, UINT index, float value)
{
    if (e->propCount >= 4) return;
    e->props[e->propCount++] = EffectProp{name, index, true, value, 0};
}

static void AddUIntProp(D2DEffect* e, UINT index, UINT32 value)
{
    if (e->propCount >= 4) return;
    e->props[e->propCount++] = EffectProp{nullptr, index, false, 0.0f, value};
}
// Builds the composition brush: an unblurred sample of whatever is behind the
// window, pushed through Saturation -> GaussianBlur.
//
// Note this is deliberately NOT CreateHostBackdropBrush. That hands back DWM's
// own acrylic, whose blur is fixed and far heavier than Windhawk's; taking the
// plain backdrop instead is what makes BlurAmount meaningful.
// Diagnostics: the last step attempted and its HRESULT, so a failure can be
// reported precisely instead of just "no brush".
static const char* g_blurStage = "(none)";
static HRESULT g_blurHr = S_OK;
#define STAGE(name, expr) do { g_blurStage = name; g_blurHr = (expr); } while (0)

static void* CreateBlurBrush(float blurAmount, float saturation)
{
    void* comp2 = nullptr;
    STAGE("ICompositor2", QI(g_compositorInspectable, IID_ICompositor2, &comp2));
    if (FAILED(g_blurHr)) return nullptr;

    HSTRING pvName = nullptr;
    WindowsCreateString(L"Windows.Foundation.PropertyValue", 32, &pvName);
    void* propStatics = nullptr;
    HRESULT hr = RoGetActivationFactory(pvName, IID_IPropertyValueStatics, &propStatics);
    WindowsDeleteString(pvName);
    if (FAILED(hr)) { SafeRelease(comp2); return nullptr; }

    HSTRING spName = nullptr;
    WindowsCreateString(L"Windows.UI.Composition.CompositionEffectSourceParameter", 55, &spName);
    void* spFactory = nullptr;
    STAGE("SourceParameterFactory", RoGetActivationFactory(spName, IID_IEffectSourceParamFactory, &spFactory));
    hr = g_blurHr;
    WindowsDeleteString(spName);
    if (FAILED(hr)) { SafeRelease(comp2); SafeRelease(propStatics); return nullptr; }

    HSTRING srcName = nullptr;
    WindowsCreateString(L"source", 6, &srcName);
    void* sourceParam = nullptr;
    STAGE("CreateSourceParameter", Slot<HRESULT(__stdcall*)(void*, HSTRING, void**)>(spFactory, EffectSourceParamFactory_Create)(
             spFactory, srcName, &sourceParam));
    hr = g_blurHr;
    SafeRelease(spFactory);
    if (FAILED(hr))
    {
        WindowsDeleteString(srcName);
        SafeRelease(comp2); SafeRelease(propStatics);
        return nullptr;
    }

    // Saturation first: blurring averages colours together, which drains them,
    // so the recipe compensates before the blur rather than after.
    D2DEffect* satNode = NewEffect(CLSID_D2D1Saturation, L"sat", propStatics, sourceParam, false);
    AddFloatProp(satNode, L"Saturation", 0, saturation);

    D2DEffect* blurNode = NewEffect(CLSID_D2D1GaussianBlur, L"blur", propStatics,
                                    (saturation > 1.001f || saturation < 0.999f) ? (void*)&satNode->vtblGraphicsEffect : sourceParam,
                                    (saturation > 1.001f || saturation < 0.999f));
    AddFloatProp(blurNode, L"BlurAmount", D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION, blurAmount);
    AddUIntProp(blurNode, D2D1_GAUSSIANBLUR_PROP_OPTIMIZATION, 1);          // balanced
    AddUIntProp(blurNode, D2D1_GAUSSIANBLUR_PROP_BORDER_MODE, D2D1_BORDER_MODE_HARD);

    void* factory = nullptr;
    STAGE("CreateEffectFactory", Slot<HRESULT(__stdcall*)(void*, void*, void**)>(g_comp, Compositor_CreateEffectFactory)(
             g_comp, &blurNode->vtblGraphicsEffect, &factory));
    hr = g_blurHr;
    // NOTE: do NOT release blurNode here. Releasing it right after the factory
    // call crashed Rainmeter (0xC0000005): the factory does not necessarily
    // keep the description alive, and tearing the node down also tore down the
    // saturation node it owns. The nodes are cheap; leak them deliberately for
    // the lifetime of the brush.
    if (FAILED(hr))
    {
        WindowsDeleteString(srcName);
        SafeRelease(comp2);
        return nullptr;
    }

    void* factoryIface = nullptr;
    void* brushRaw = nullptr;
    void* effectBrush = nullptr;
    STAGE("CreateBrush", S_OK);
    if (SUCCEEDED(g_blurHr = QI(factory, IID_IEffectFactory, &factoryIface)) &&
        SUCCEEDED(g_blurHr = Slot<HRESULT(__stdcall*)(void*, void**)>(factoryIface, EffectFactory_CreateBrush)(factoryIface, &brushRaw)) &&
        SUCCEEDED(g_blurHr = QI(brushRaw, IID_IEffectBrush, &effectBrush)))
    {
        void* backdrop = nullptr;
        if (SUCCEEDED(Slot<HRESULT(__stdcall*)(void*, void**)>(comp2, Compositor2_CreateBackdropBrush)(comp2, &backdrop)))
        {
            Slot<HRESULT(__stdcall*)(void*, HSTRING, void*)>(effectBrush, EffectBrush_SetSourceParameter)(
                effectBrush, srcName, backdrop);
            SafeRelease(backdrop);
        }
    }

    WindowsDeleteString(srcName);
    SafeRelease(factoryIface);
    SafeRelease(brushRaw);
    SafeRelease(factory);
    SafeRelease(comp2);
    // propStatics is intentionally NOT released: the effect nodes hold a
    // borrowed pointer to it and D2D may re-read the properties later.
    return effectBrush;   // caller releases
}
// A glass window: no redirection bitmap (so composition can paint it), no
// input, parked in the same band as its owner and moved with it.

struct BlurWindow {
    HWND hwnd = nullptr;
    void* target = nullptr;      // ICompositionTarget
    void* rootVisual = nullptr;  // IVisual of the blur sprite
    void* blurGeom = nullptr;    // rounded rect geometry, resized with the window
    void* tintVisual = nullptr;
    void* tintGeom = nullptr;
};

static bool MakeRoundedClip(float w, float h, float radius, void** clipOut, void** geomOut) {
    void* geom = nullptr;
    if (FAILED(Slot<HRESULT(__stdcall*)(void*, void**)>(g_comp5, Compositor5_CreateRoundedRectGeom)(g_comp5, &geom)))
        return false;

    void* geomIface = nullptr;
    if (FAILED(QI(geom, IID_IRoundedRectGeom, &geomIface))) { SafeRelease(geom); return false; }
    AbiVector2 size{w, h}, corner{radius, radius};
    Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(geomIface, RoundedRect_put_Size)(geomIface, size);
    Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(geomIface, RoundedRect_put_CornerRadius)(geomIface, corner);

    void* clip = nullptr;
    HRESULT hr = Slot<HRESULT(__stdcall*)(void*, void*, void**)>(
        g_comp6, Compositor6_CreateGeometricClipWith)(g_comp6, geom, &clip);
    SafeRelease(geom);
    if (FAILED(hr)) { SafeRelease(geomIface); return false; }

    *clipOut = clip;
    *geomOut = geomIface;   // kept so the clip can be resized later
    return true;
}

static bool MakeSprite(void* brush, float w, float h, float radius,
                       void** spriteOut, void** visualOut, void** geomOut) {
    void* sprite = nullptr;
    if (FAILED(Slot<HRESULT(__stdcall*)(void*, void**)>(g_comp, Compositor_CreateSpriteVisual)(g_comp, &sprite)))
        return false;

    void* spriteIface = nullptr;
    if (SUCCEEDED(QI(sprite, IID_ISpriteVisual, &spriteIface))) {
        if (brush) Slot<HRESULT(__stdcall*)(void*, void*)>(spriteIface, SpriteVisual_put_Brush)(spriteIface, brush);
        SafeRelease(spriteIface);
    }

    void* visual = nullptr;
    if (FAILED(QI(sprite, IID_IVisual, &visual))) { SafeRelease(sprite); return false; }

    AbiVector2 size{w, h};
    Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(visual, Visual_put_Size)(visual, size);

    void* clip = nullptr;
    void* geom = nullptr;
    if (MakeRoundedClip(w, h, radius, &clip, &geom)) {
        Slot<HRESULT(__stdcall*)(void*, void*)>(visual, Visual_put_Clip)(visual, clip);
        SafeRelease(clip);
    }

    *spriteOut = sprite;
    *visualOut = visual;
    *geomOut = geom;
    return true;
}

static LRESULT CALLBACK BlurWndProc(HWND hwnd, UINT msg, WPARAM w, LPARAM l) {
    return DefWindowProcW(hwnd, msg, w, l);
}

static void RegisterBlurClass() {
    static bool registered = false;
    if (registered) return;
    WNDCLASSW wc = {};
    wc.lpfnWndProc = BlurWndProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"BatteryIslandGlass";
    RegisterClassW(&wc);
    registered = true;
}

static bool CreateBlurWindow(BlurWindow& glass, int x, int y, int w, int h, float radius) {
    if (!EnsureCompositor()) return false;
    RegisterBlurClass();

    glass.hwnd = nullptr;
    if (HMODULE user32 = GetModuleHandleW(L"user32.dll")) {
        auto createInBand = (pCreateWindowInBand)GetProcAddress(user32, "CreateWindowInBand");
        if (createInBand) {
            glass.hwnd = createInBand(
                WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_TOPMOST |
                    WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
                L"BatteryIslandGlass", L"Battery Island Glass", WS_POPUP,
                x, y, w, h, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr,
                ZBID_IMMERSIVE_NOTIFICATION);
        }
    }
    if (!glass.hwnd) {
        glass.hwnd = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_TOPMOST |
                WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
            L"BatteryIslandGlass", L"Battery Island Glass", WS_POPUP,
            x, y, w, h, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    }
    if (!glass.hwnd) { FileLog(L"glass window creation failed %lu", GetLastError()); return false; }

    void* rawTarget = nullptr;
    if (FAILED(Slot<HRESULT(__stdcall*)(void*, HWND, BOOL, void**)>(
            g_desktopInterop, DesktopInterop_CreateDesktopWindowTarget)(
                g_desktopInterop, glass.hwnd, TRUE, &rawTarget))) {
        FileLog(L"CreateDesktopWindowTarget failed");
        return false;
    }
    HRESULT hr = QI(rawTarget, IID_ICompositionTarget, &glass.target);
    SafeRelease(rawTarget);
    if (FAILED(hr)) return false;

    void* blurBrush = CreateBlurBrush(g_settings.blurAmount, g_settings.saturation);
    if (!blurBrush) { FileLog(L"blur brush unavailable"); return false; }

    AbiColor tint{(BYTE)g_settings.tintA, (BYTE)g_settings.tintR,
                  (BYTE)g_settings.tintG, (BYTE)g_settings.tintB};
    void* tintBrush = nullptr;
    Slot<HRESULT(__stdcall*)(void*, AbiColor, void**)>(
        g_comp, Compositor_CreateColorBrushWithColor)(g_comp, tint, &tintBrush);

    void* blurSprite = nullptr;
    void* tintSprite = nullptr;
    bool ok = MakeSprite(blurBrush, (float)w, (float)h, radius,
                         &blurSprite, &glass.rootVisual, &glass.blurGeom) &&
              MakeSprite(tintBrush, (float)w, (float)h, radius,
                         &tintSprite, &glass.tintVisual, &glass.tintGeom);
    SafeRelease(blurBrush);
    SafeRelease(tintBrush);
    if (!ok) return false;

    // Tint rides on top of the blur inside the same clipped sprite.
    void* container = nullptr;
    if (SUCCEEDED(QI(blurSprite, IID_IContainerVisual, &container))) {
        void* children = nullptr;
        if (SUCCEEDED(Slot<HRESULT(__stdcall*)(void*, void**)>(
                container, ContainerVisual_get_Children)(container, &children))) {
            void* collection = nullptr;
            if (SUCCEEDED(QI(children, IID_IVisualCollection, &collection))) {
                Slot<HRESULT(__stdcall*)(void*, void*)>(
                    collection, VisualCollection_InsertAtTop)(collection, glass.tintVisual);
                SafeRelease(collection);
            }
            SafeRelease(children);
        }
        SafeRelease(container);
    }
    SafeRelease(blurSprite);
    SafeRelease(tintSprite);

    Slot<HRESULT(__stdcall*)(void*, void*)>(glass.target, CompositionTarget_put_Root)(
        glass.target, glass.rootVisual);

    ShowWindow(glass.hwnd, SW_SHOWNOACTIVATE);
    return true;
}

static void MoveBlurWindow(BlurWindow& glass, int x, int y, int w, int h, HWND above) {
    if (!glass.hwnd) return;

    // Keep the glass immediately below the surface it backs.
    SetWindowPos(glass.hwnd, above, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);

    AbiVector2 size{(float)w, (float)h};
    if (glass.rootVisual)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.rootVisual, Visual_put_Size)(glass.rootVisual, size);
    if (glass.tintVisual)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.tintVisual, Visual_put_Size)(glass.tintVisual, size);
    if (glass.blurGeom)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.blurGeom, RoundedRect_put_Size)(glass.blurGeom, size);
    if (glass.tintGeom)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.tintGeom, RoundedRect_put_Size)(glass.tintGeom, size);
}

// The glass is a separate composition-hosted window, so the layered content's
// fade does not touch it. Without this it stayed fully opaque through the
// whole fade and then blinked out, which read as the panel vanishing early.
static void SetBlurOpacity(BlurWindow& glass, float opacity) {
    if (!glass.rootVisual) return;
    Slot<HRESULT(__stdcall*)(void*, float)>(glass.rootVisual, Visual_put_Opacity)(
        glass.rootVisual, opacity);
}

// Slides the blur inside its window. The window bounds do the clipping, so
// nothing has to be resized or regioned frame by frame.
static void SetBlurOffset(BlurWindow& glass, float dy) {
    if (!glass.rootVisual) return;
    AbiVector3 offset{0.0f, dy, 0.0f};
    Slot<HRESULT(__stdcall*)(void*, AbiVector3)>(glass.rootVisual, Visual_put_Offset)(
        glass.rootVisual, offset);
}

// Places the glass INSIDE its window: offset and size of the visuals only,
// the window itself untouched. Used while the flyout plate changes size, so
// the resize is one compositor update rather than a window move.
static void SetBlurRect(BlurWindow& glass, float x, float y, int w, int h) {
    if (!glass.rootVisual) return;
    AbiVector3 offset{x, y, 0.0f};
    Slot<HRESULT(__stdcall*)(void*, AbiVector3)>(glass.rootVisual, Visual_put_Offset)(
        glass.rootVisual, offset);
    AbiVector2 size{(float)w, (float)h};
    Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.rootVisual, Visual_put_Size)(glass.rootVisual, size);
    if (glass.tintVisual)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.tintVisual, Visual_put_Size)(glass.tintVisual, size);
    if (glass.blurGeom)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.blurGeom, RoundedRect_put_Size)(glass.blurGeom, size);
    if (glass.tintGeom)
        Slot<HRESULT(__stdcall*)(void*, AbiVector2)>(glass.tintGeom, RoundedRect_put_Size)(glass.tintGeom, size);
}

static void HideBlurWindow(BlurWindow& glass) {
    if (glass.hwnd) ShowWindow(glass.hwnd, SW_HIDE);
}

static void DestroyBlurWindow(BlurWindow& glass) {
    SafeRelease(glass.blurGeom);
    SafeRelease(glass.tintGeom);
    SafeRelease(glass.rootVisual);
    SafeRelease(glass.tintVisual);
    SafeRelease(glass.target);
    if (glass.hwnd) { DestroyWindow(glass.hwnd); glass.hwnd = nullptr; }
}


// ---------------------------------------------------------------- data

struct DeviceInfo {
    const char* key;
    const wchar_t* shortLabel;
    std::wstring name;
    int percent = -1;
    bool charging = false;
};

static std::vector<DeviceInfo> g_devices = {
    {"MOUSE", L"M", L"Mouse", -1, false},
    {"BUDSL", L"L", L"Buds L", -1, false},
    {"BUDSR", L"R", L"Buds R", -1, false},
};

static bool ReadStatusFile(std::string& out) {
    HANDLE h = CreateFileW(L"C:\\ProgramData\\BatteryTray\\status.txt", GENERIC_READ,
                           FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    char buffer[4096];
    DWORD read = 0;
    BOOL ok = ReadFile(h, buffer, sizeof(buffer) - 1, &read, nullptr);
    CloseHandle(h);
    if (!ok) return false;
    buffer[read] = '\0';
    out.assign(buffer, read);
    return true;
}

static bool FindValue(const std::string& text, const std::string& key, std::string& value) {
    std::string needle = "\n" + key + "=";
    size_t start;
    size_t pos = text.find(needle);
    if (pos == std::string::npos) {
        needle = key + "=";
        if (text.compare(0, needle.size(), needle) != 0) return false;
        start = needle.size();
    } else {
        start = pos + needle.size();
    }
    size_t end = text.find('\n', start);
    if (end == std::string::npos) end = text.size();
    value = text.substr(start, end - start);
    while (!value.empty() && (value.back() == '\r' || value.back() == ' ')) value.pop_back();
    return true;
}

static std::wstring Widen(const std::string& s) {
    if (s.empty()) return L"";
    int len = MultiByteToWideChar(CP_ACP, 0, s.c_str(), (int)s.size(), nullptr, 0);
    std::wstring w((size_t)len, L'\0');
    MultiByteToWideChar(CP_ACP, 0, s.c_str(), (int)s.size(), w.data(), len);
    return w;
}

static bool RefreshDevices() {
    std::string text;
    if (!ReadStatusFile(text)) return false;

    bool changed = false;
    for (auto& dev : g_devices) {
        std::string key = dev.key, value;
        int percent = -1;
        if (FindValue(text, key + "_PCT", value)) { try { percent = std::stoi(value); } catch (...) {} }
        bool charging = false;
        if (FindValue(text, key + "_CHG", value)) charging = (value == "1");
        std::wstring name = dev.name;
        if (FindValue(text, key + "_NAME", value)) name = Widen(value);

        if (percent != dev.percent || charging != dev.charging || name != dev.name) {
            dev.percent = percent;
            dev.charging = charging;
            dev.name = name;
            changed = true;
        }
    }
    return changed;
}

// ---------------------------------------------------------------- window
//
// Two windows, deliberately:
//  * the pill never changes size and only ever shows the donut row;
//  * the list is a SEPARATE flyout that rises above the taskbar, the way the
//    notification center does when the clock is clicked.
// Growing the pill in place was the earlier design and it fought the taskbar
// masking; a second top-level window in the shell band passes over it cleanly.

static HWND g_pill = nullptr;
static HWND g_flyout = nullptr;
static BlurWindow g_pillGlass;
static BlurWindow g_flyoutGlass;
static bool g_running = false;
static bool g_pointerInPill = false;
static bool g_pointerInFlyout = false;
static bool g_tracking = false;
static bool g_flyoutTracking = false;
static double g_reveal = 0.0;        // 0 hidden, 1 fully risen
static bool g_revealTarget = false;
static double g_glowPhase = 0.0;     // 0..1, drives the charging pulse
static bool g_glowRunning = false;
// How far the panel is still pushed down inside its window, in pixels.
static float g_slideDy = 0;
// Free mode: the flyout opens below the pill when there is no room above it.
static bool g_flyoutBelow = false;
// Free mode drag: left button held on the pill and moved past a threshold.
static bool g_dragArmed = false;
static bool g_dragging = false;
static POINT g_dragStart = {};
static POINT g_dragOrigin = {};

// One flyout window serves both islands. Moving from one pill to the other
// while it is open keeps the window where it is and only crossfades the
// content, instead of closing and reopening it.
enum FlyoutContent { FC_BATTERY, FC_AUDIO, FC_LOCK, FC_MEDIA };
static FlyoutContent g_flyoutContent = FC_BATTERY;
static FlyoutContent g_swipeFrom = FC_BATTERY;  // outgoing content while swiping
static bool g_swiping = false;        // content swipe in progress
static float g_swipe = 0.0f;          // 0..1 progress of the swipe
static int g_swipeDir = 1;            // +1: new content enters from the right
static int g_flyoutCX = 0;            // centre x chosen when the flyout opened
static FlyoutContent g_hoverContent = FC_BATTERY;  // section under the pointer
static int g_aHoverRow = -1;          // audio row under the pointer, -1 none
#define IDT_FADE 7

// Audio and lock sections (defined after the painters they share).
static bool AudioIslandActive();
static bool LockIslandActive();
static int AudioSectionW();
static int LockSectionW();
static int AudioFlyoutH();
static void PaintAudioSection(Graphics& g, int x, int w, int h);
static void PaintLockSection(Graphics& g, int x, int w, int h);
static void PaintAudioRows(Graphics& g, int width);
static void PaintLockRows(Graphics& g, int width);
static void AudioFlyoutMouseMove(int y);
static void AudioFlyoutLeave();
static void AudioFlyoutClick(int y);
static bool RefreshAudio();
static void AudioAfterVolumeChange();
static void LockFlyoutMouseMove(int x, int y);
static void LockFlyoutClick(int x, int y);
static int LockFlyoutW();
static int LockFlyoutH();
static bool AudioVolumeDragActive();
static bool AudioHandleButtonDown(int px, int py);
static void AudioHandleDrag(int px, int py);
static void AudioEndVolumeDrag();
static void AudioHandleWheel(int wheelDelta);
static void AudioInit(HWND pill);
static void LockInit(HWND pill);
static bool AudioOnTimer(HWND hwnd, WPARAM id);
static bool LockOnTimer(HWND hwnd, WPARAM id);
// Media section (Fluent Media Player port), defined after the painters.
static bool MediaIslandActive();
static int MediaSectionW();
static int MediaTextW();
static int MediaTextMaxW();
static int MediaFlyoutH();
static void PaintMediaSection(Graphics& g, int x, int w, int h);
static void PaintMediaRows(Graphics& g, int width);
static void MediaFlyoutMouseMove(int x, int y);
static void MediaFlyoutButtonDown(int x, int y);
static void MediaFlyoutClick(int x, int y);
static void MediaFlyoutLeave();
static void MediaHandleMouseMove(int px, int py);
static bool MediaHoverOpensPanel(int px, int py);
static void MediaHandleLeave();
static bool MediaHandleButtonDown(int px, int py);
static void MediaHandleButtonUp(int px, int py);
static bool MediaButtonPressed();
static void MediaHandleWheel(int delta);
static void MediaShowContextMenu(HWND hwnd, POINT screen);
static void MediaInit(HWND pill);
static void MediaShutdown();
static bool MediaOnTimer(HWND hwnd, WPARAM id);
static void MediaRefreshUi(HWND pill);
#define APP_WM_MEDIA (WM_APP + 2)
#define APP_WM_AUDIO (WM_APP + 3)   // a background device switch finished
#define APP_WM_SETTINGS (WM_APP + 4)  // settings changed: reload ON the UI thread
static void ApplyWindowLook(HWND hwnd);
static void RepositionIslands();
static void LoadSettings();

#define IDT_POLL    1
#define IDT_REVEAL  2
#define IDT_LINGER  3
#define IDT_FULLSCREEN 4
#define IDT_GLOW    5
#define APP_WM_CLOSE (WM_APP + 1)

static const int kFlyoutW = 320;
static const int kFlyoutRowH = 50;
static const int kFlyoutPad = 20;
static const int kFlyoutHeadH = 56;   // title plus divider
static const int kFlyoutBottomPad = 12;
static const int kFlyoutH = kFlyoutHeadH + kFlyoutRowH * 3 + kFlyoutBottomPad;
static const int kFlyoutGap = 8;      // clearance above the pills, matching the shell menus
// The flyout WINDOW is always this big; the plate is drawn inside it, flush
// with the edge facing the pill. A window that is moved and resized every
// frame of a size change tears (SetWindowPos and UpdateLayeredWindow are two
// separate updates), so the window never changes while open - only the plate
// inside it does. The slack absorbs the easing's overshoot.
static const int kFlyoutMaxRows = 6;  // = kAudioMaxRows
static const int kFlyoutWinW = 320;
static const int kFlyoutWinH = kFlyoutHeadH + kFlyoutRowH * kFlyoutMaxRows + kFlyoutBottomPad + 16;
static float g_plateX = 0, g_plateY = 0;   // where the plate sits inside the window
static const int kRiseDistance = 24;  // travel while fading in

// The donut has to be wide enough to carry a device icon in the middle, which
// is what sets the collapsed width rather than the other way round.
static const int kDonutSize = 34;
static const int kDonutGap = 8;
static const int kPillPad = 10;
// The pill is exactly as wide as its contents: padding, three donuts, two gaps.
static const int kPillWidth = kPillPad * 2 + kDonutSize * 3 + kDonutGap * 2;

// The stored width is only a hint: the contents decide the real one. A setting
// left over from an older, smaller donut size clipped the icons at both ends,
// so anything narrower than the contents is ignored.
static int BatteryW() {
    return g_settings.collapsedW > kPillWidth ? g_settings.collapsedW : kPillWidth;
}

// One pill, three sections: pad [lock] lockGap [battery] islandGap [audio] pad.
// A section that is switched off takes no width and no gap; the two end
// paddings are free extra space inside the plate.
static int PillH();
static int MediaSectionX() { return g_settings.islandPadLeft; }
static int LockSectionX() {
    return MediaSectionX() + (MediaIslandActive() ? MediaSectionW() + g_settings.mediaGap : 0);
}
static int BatterySectionX() {
    return LockSectionX() + (LockIslandActive() ? LockSectionW() + g_settings.lockGap : 0);
}
static int AudioSectionX() { return BatterySectionX() + BatteryW() + g_settings.islandGap; }
static int PillW() {
    int w = g_settings.islandPadLeft + BatteryW() + g_settings.islandPadRight;
    if (MediaIslandActive()) w += MediaSectionW() + g_settings.mediaGap;
    if (LockIslandActive()) w += LockSectionW() + g_settings.lockGap;
    if (AudioIslandActive()) w += g_settings.islandGap + AudioSectionW();
    return w;
}
// Which section a pill-local x falls in; the gaps go with their neighbours.
static FlyoutContent SectionAt(int x) {
    if (AudioIslandActive() && x >= AudioSectionX() - g_settings.islandGap / 2) return FC_AUDIO;
    if (MediaIslandActive() && x < LockSectionX() - g_settings.mediaGap / 2) return FC_MEDIA;
    if (LockIslandActive() && x < LockSectionX() + LockSectionW() + g_settings.lockGap / 2) return FC_LOCK;
    return FC_BATTERY;
}

static int PillH() {
    return g_settings.freeMode ? g_settings.freeH
                               : g_settings.dockBottom - g_settings.dockTop;
}
// The monitor the free position is anchored to, by device name ("DISPLAY1",
// the "\\.\" prefix dropped). Unknown or empty falls back to the primary
// monitor. The work area is used, so a taskbar on that monitor is respected.
static std::wstring MonitorDeviceName(HMONITOR monitor) {
    MONITORINFOEXW info = {};
    info.cbSize = sizeof(info);
    if (!GetMonitorInfoW(monitor, &info)) return L"";
    std::wstring dev = info.szDevice;
    size_t tail = dev.find_last_of(L'\\');
    if (tail != std::wstring::npos) dev = dev.substr(tail + 1);
    return dev;
}

// The monitor's device-interface ID (\?\DISPLAY#DEF2700#7&...&UID260#{...}).
// Unlike DISPLAYn, which Windows renumbers across reboots (the anchor
// monitor came back as DISPLAY2 and the island landed on the primary, now
// DISPLAY1), this is tied to the physical monitor and its port.
static std::wstring MonitorInterfaceId(HMONITOR monitor) {
    MONITORINFOEXW info = {};
    info.cbSize = sizeof(info);
    if (!GetMonitorInfoW(monitor, &info)) return L"";
    DISPLAY_DEVICEW dd = {};
    dd.cb = sizeof(dd);
    if (!EnumDisplayDevicesW(info.szDevice, 0, &dd, EDD_GET_DEVICE_INTERFACE_NAME)) return L"";
    return dd.DeviceID;
}

static bool MonitorMatches(HMONITOR monitor, const std::wstring& wanted) {
    if (wanted.empty()) return false;
    if (_wcsicmp(MonitorDeviceName(monitor).c_str(), wanted.c_str()) == 0) return true;
    std::wstring id = MonitorInterfaceId(monitor), w = wanted;
    for (auto& c : id) c = towlower(c);
    for (auto& c : w) c = towlower(c);
    return !w.empty() && id.find(w) != std::wstring::npos;
}

struct MonitorLookup {
    const std::wstring* wanted;
    RECT rc;
    bool found;
};

static BOOL CALLBACK FindMonitorProc(HMONITOR monitor, HDC, LPRECT, LPARAM lp) {
    auto* look = (MonitorLookup*)lp;
    if (!MonitorMatches(monitor, *look->wanted)) return TRUE;
    MONITORINFO info = {sizeof(info)};
    if (!GetMonitorInfoW(monitor, &info)) return TRUE;
    look->rc = info.rcWork;
    look->found = true;
    return FALSE;
}

static RECT LookupFreeAnchorRect() {
    MonitorLookup look = {&g_settings.freeMonitor, {}, false};
    if (!g_settings.freeMonitor.empty()) {
        EnumDisplayMonitors(nullptr, nullptr, FindMonitorProc, (LPARAM)&look);
    }
    if (!look.found) {
        MONITORINFO info = {sizeof(info)};
        POINT origin = {0, 0};
        GetMonitorInfoW(MonitorFromPoint(origin, MONITOR_DEFAULTTOPRIMARY), &info);
        look.rc = info.rcWork;
    }
    return look.rc;
}

// The lookup asks the driver for each monitor's interface ID until one
// matches (~0.8ms a monitor), and the pill position is derived several times
// a frame - which made every animation frame 6-19ms slower, the most on
// monitors late in the enumeration order. The result is kept for a second:
// a changed anchor (drag) looks up again at once, and monitors being
// re-arranged or a work area changing is picked up within that second.
static RECT FreeAnchorRect() {
    static std::wstring cachedFor;
    static RECT cached = {};
    static ULONGLONG cachedAt = 0;
    ULONGLONG now = GetTickCount64();
    if (cachedAt == 0 || now - cachedAt > 1000 || cachedFor != g_settings.freeMonitor) {
        cached = LookupFreeAnchorRect();
        cachedFor = g_settings.freeMonitor;
        cachedAt = now;
    }
    return cached;
}

static int PillLeft() {
    if (!g_settings.freeMode) return g_settings.dockLeft - g_settings.gap - PillW();
    if (!g_settings.freeAnchorBR) return g_settings.freeX;
    RECT rc = FreeAnchorRect();
    int left = g_settings.freeFromLeft ? rc.left + g_settings.freeX
                                       : rc.right - g_settings.freeX - PillW();
    // A long track name must not push the island onto the next monitor: keep
    // it inside the anchor monitor's work area, the far edge giving way first.
    // Not while dragging - the pill has to be able to cross to another monitor.
    if (!g_dragging) {
        if (left + PillW() > rc.right) left = rc.right - PillW();
        if (left < rc.left) left = rc.left;
    }
    return left;
}
static int PillTop() {
    if (!g_settings.freeMode) return g_settings.dockTop;
    if (!g_settings.freeAnchorBR) return g_settings.freeY;
    return FreeAnchorRect().bottom - g_settings.freeY - PillH();
}

// Sets the free position so the pill's top-left lands at (left, top): as
// margins from the monitor under the pill when anchored bottom-right, so a
// drag re-anchors to wherever it was dropped; as the point itself otherwise.
static void SetFreePositionFromRect(int left, int top) {
    if (!g_settings.freeAnchorBR) {
        g_settings.freeX = left;
        g_settings.freeY = top;
        return;
    }
    POINT centre = {left + PillW() / 2, top + PillH() / 2};
    HMONITOR monitor = MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST);
    MONITORINFO info = {sizeof(info)};
    if (!GetMonitorInfoW(monitor, &info)) return;
    {
        std::wstring id = MonitorInterfaceId(monitor);
        g_settings.freeMonitor = id.empty() ? MonitorDeviceName(monitor) : id;
    }
    // Keep the edge nearer to the drop fixed: on the left half of the
    // monitor the island grows to the right, on the right half to the left.
    g_settings.freeFromLeft = centre.x < (info.rcWork.left + info.rcWork.right) / 2;
    if (g_settings.freeFromLeft) {
        g_settings.freeX = left - info.rcWork.left;
        g_settings.freeY = info.rcWork.bottom - (top + PillH());
        return;
    }
    g_settings.freeX = info.rcWork.right - (left + PillW());
    g_settings.freeY = info.rcWork.bottom - (top + PillH());
}

// Snaps a dropped top-left to the work-area edges of the monitor under the
// pill: any edge within snapDistance pulls the island to snapMargin from it.
// Returns whether anything moved.
static bool SnapToEdges(int& left, int& top) {
    if (g_settings.snapDistance <= 0) return false;
    POINT centre = {left + PillW() / 2, top + PillH() / 2};
    HMONITOR monitor = MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST);
    MONITORINFO info = {sizeof(info)};
    if (!GetMonitorInfoW(monitor, &info)) return false;
    const RECT& work = info.rcWork;
    const int dist = g_settings.snapDistance;
    const int margin = g_settings.snapMargin;
    int newLeft = left, newTop = top;
    if (abs(left - work.left) <= dist + margin) newLeft = work.left + margin;
    else if (abs(work.right - (left + PillW())) <= dist + margin) newLeft = work.right - margin - PillW();
    if (abs(top - work.top) <= dist + margin) newTop = work.top + margin;
    else if (abs(work.bottom - (top + PillH())) <= dist + margin) newTop = work.bottom - margin - PillH();
    if (newLeft == left && newTop == top) return false;
    left = newLeft;
    top = newTop;
    return true;
}


// g_reveal is raw linear progress; the character of the motion lives here.
// Opening covers most of the distance in the first third and then brakes hard
// into place. Closing just accelerates away, which is what the shell does too.
static double Eased() {
    double p = g_reveal;
    if (p <= 0.0) return 0.0;
    if (p >= 1.0) return 1.0;
    if (g_revealTarget) return 1.0 - pow(1.0 - p, 4.5);
    return p * p;
}

// Level bands. Bright enough to carry the reading at a glance on pale glass,
// but pulled back from the near-fluorescent version: at full saturation they
// stopped looking like part of a Windows app.
static Color LevelColor(int percent) {
    if (percent < 0) return Color(0, 0, 0, 0);
    if (percent <= 20) return Color(255, 226, 82, 76);
    if (percent <= 40) return Color(255, 233, 166, 48);
    return Color(255, 96, 202, 100);
}

static const Color kInk = Color(255, 16, 16, 20);
static const Color kInkSoft = Color(170, 60, 60, 68);
// Icon strokes are thin, so matching the text's alpha makes them read lighter
// than the text beside them. This is deliberately heavier to compensate.
static const Color kInkFaint = Color(205, 66, 66, 74);
static const Color kDisconnected = Color(255, 214, 40, 40);
static const Color kTrack = Color(46, 0, 0, 0);

static bool AnyCharging() {
    for (const auto& dev : g_devices)
        if (dev.charging && dev.percent >= 0) return true;
    return false;
}

// ---------------------------------------------------------------- rendering
//
// Both surfaces are presented with UpdateLayeredWindow and a 32-bit
// premultiplied DIB rather than SetLayeredWindowAttributes.
//
// That was the cause of the earlier "nothing renders" behaviour: a layered
// window driven by SetLayeredWindowAttributes has ONE alpha for the whole
// window and no per-pixel alpha, so anything drawn semi-transparent either
// vanished or turned opaque, and the rounded corners could only come from DWM
// (capped at ~8px). With a per-pixel alpha surface the plate is drawn here at
// any radius, antialiased, and the transparent area lets what is behind show
// through.

static void RoundedRectPath(GraphicsPath& path, REAL x, REAL y, REAL w, REAL h, REAL r) {
    REAL d = r * 2;
    path.Reset();
    path.AddArc(x, y, d, d, 180.0f, 90.0f);
    path.AddArc(x + w - d, y, d, d, 270.0f, 90.0f);
    path.AddArc(x + w - d, y + h - d, d, d, 0.0f, 90.0f);
    path.AddArc(x, y + h - d, d, d, 90.0f, 90.0f);
    path.CloseFigure();
}


// ------------------------------------------------------------------- text
//
// Text is NOT drawn with GDI+. GDI+ renders glyphs through the old GDI
// rasteriser, and on an alpha surface that leaves a soft grey ramp around
// every stem - the washed-out look that does not match anything else in the
// shell. Windows 11's own UI draws its text with DirectWrite grayscale
// antialiasing, so this does the same: a D2D DC render target rasterises the
// strings into a scratch premultiplied DIB, which is then alpha-blended over
// the GDI+ artwork. It cannot render straight onto the shared surface because
// EndDraw blits its content over the bound DC and would erase the shapes.

static ID2D1Factory* g_d2d = nullptr;
static IDWriteFactory* g_dwrite = nullptr;
static ID2D1DCRenderTarget* g_textRt = nullptr;   // valid only inside a present
static float g_textAlpha = 1.0f;   // multiplier for DrawUiText (title crossfade)

enum TextStyle { TS_BODY, TS_STRONG, TS_CAPTION, TS_TITLE };
enum TextAlign { TXA_LEFT, TXA_RIGHT, TXA_CENTRE };

static void InitTextStack() {
    if (!g_d2d) {
        D2D1_FACTORY_OPTIONS options = {};
        D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof(ID2D1Factory),
                          &options, (void**)&g_d2d);
    }
    if (!g_dwrite) {
        DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                            (IUnknown**)&g_dwrite);
    }
}

static void ShutdownTextStack() {
    if (g_dwrite) { g_dwrite->Release(); g_dwrite = nullptr; }
    if (g_d2d) { g_d2d->Release(); g_d2d = nullptr; }
}

// The Windows 11 type ramp: Body 14, Body Strong 14 semibold, Caption 12.
static IDWriteTextFormat* TextFormatFor(TextStyle style, TextAlign align) {
    static IDWriteTextFormat* cache[4][3] = {};
    if (!g_dwrite) return nullptr;
    if (cache[style][align]) return cache[style][align];

    FLOAT size = 14.0f;
    DWRITE_FONT_WEIGHT weight = DWRITE_FONT_WEIGHT_NORMAL;
    switch (style) {
    case TS_STRONG:  weight = DWRITE_FONT_WEIGHT_SEMI_BOLD; break;
    case TS_CAPTION: size = 12.0f; weight = DWRITE_FONT_WEIGHT_SEMI_BOLD; break;
    case TS_TITLE:   size = 14.0f; weight = DWRITE_FONT_WEIGHT_SEMI_BOLD; break;
    default: break;
    }

    IDWriteTextFormat* format = nullptr;
    // Segoe UI Variable is the Windows 11 UI face; older builds fall back.
    if (FAILED(g_dwrite->CreateTextFormat(L"Segoe UI Variable Text", nullptr, weight,
                                          DWRITE_FONT_STYLE_NORMAL,
                                          DWRITE_FONT_STRETCH_NORMAL, size, L"ko-kr",
                                          &format))) {
        if (FAILED(g_dwrite->CreateTextFormat(L"Segoe UI", nullptr, weight,
                                              DWRITE_FONT_STYLE_NORMAL,
                                              DWRITE_FONT_STRETCH_NORMAL, size, L"ko-kr",
                                              &format))) {
            return nullptr;
        }
    }
    format->SetTextAlignment(align == TXA_RIGHT   ? DWRITE_TEXT_ALIGNMENT_TRAILING
                             : align == TXA_CENTRE ? DWRITE_TEXT_ALIGNMENT_CENTER
                                                  : DWRITE_TEXT_ALIGNMENT_LEADING);
    format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
    format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    cache[style][align] = format;
    return format;
}

// Width of a string in its style, for placing things beside it.
static REAL MeasureUiText(PCWSTR text, TextStyle style) {
    if (!g_dwrite || !text) return 0.0f;
    IDWriteTextFormat* format = TextFormatFor(style, TXA_LEFT);
    if (!format) return 0.0f;
    IDWriteTextLayout* layout = nullptr;
    if (FAILED(g_dwrite->CreateTextLayout(text, (UINT32)wcslen(text), format,
                                          4096.0f, 64.0f, &layout))) {
        return 0.0f;
    }
    DWRITE_TEXT_METRICS metrics = {};
    layout->GetMetrics(&metrics);
    layout->Release();
    return metrics.width;
}

static void DrawUiText(PCWSTR text, TextStyle style, TextAlign align,
                       REAL x, REAL y, REAL w, REAL h, const Color& color) {
    if (!g_textRt || !text) return;
    IDWriteTextFormat* format = TextFormatFor(style, align);
    if (!format) return;

    ID2D1SolidColorBrush* brush = nullptr;
    D2D1_COLOR_F rgba = {color.GetR() / 255.0f, color.GetG() / 255.0f,
                         color.GetB() / 255.0f, color.GetA() / 255.0f * g_textAlpha};
    if (FAILED(g_textRt->CreateSolidColorBrush(rgba, &brush))) return;

    D2D1_RECT_F box = {x, y, x + w, y + h};
    g_textRt->DrawText(text, (UINT32)wcslen(text), format, box, brush,
                       (D2D1_DRAW_TEXT_OPTIONS)(D2D1_DRAW_TEXT_OPTIONS_CLIP | 0x4 /* ENABLE_COLOR_FONT */));
    brush->Release();
}

// Draw through the callback into an alpha surface and push it to the window.
// windowAlpha fades the whole surface, which is how the flyout eases in.
//
// The drawing target is a Gdiplus::Bitmap wrapping the DIB bits as
// PixelFormat32bppPARGB, not a Graphics built straight from the DC. That
// matters: a Graphics over a DC treats the surface as 32bppRGB and leaves the
// alpha channel undefined, so every antialiased edge - donut arcs, glyph
// outlines, the plate rim - ended up with wrong coverage and looked dirty.
// Drawing into a premultiplied bitmap makes GDI+ composite properly, and no
// manual premultiply pass is needed afterwards.
static void PresentLayered(HWND hwnd, int width, int height, BYTE windowAlpha,
                           void (*draw)(Graphics&, int, int), const POINT* at = nullptr) {
    if (!hwnd || width <= 0 || height <= 0) return;

    BITMAPINFO info = {};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;   // top-down
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;

    HDC screenDc = GetDC(nullptr);
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(screenDc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bitmap) { ReleaseDC(nullptr, screenDc); return; }

    HDC memDc = CreateCompatibleDC(screenDc);
    HGDIOBJ oldBitmap = SelectObject(memDc, bitmap);
    memset(bits, 0, (size_t)width * height * 4);

    // Scratch surface for the DirectWrite pass.
    void* textBits = nullptr;
    HBITMAP textBitmap = CreateDIBSection(screenDc, &info, DIB_RGB_COLORS, &textBits,
                                          nullptr, 0);
    HDC textDc = textBitmap ? CreateCompatibleDC(screenDc) : nullptr;
    HGDIOBJ oldTextBitmap = nullptr;
    bool textReady = false;
    if (textDc) {
        oldTextBitmap = SelectObject(textDc, textBitmap);
        memset(textBits, 0, (size_t)width * height * 4);
        InitTextStack();
        if (g_d2d) {
            D2D1_RENDER_TARGET_PROPERTIES props = {};
            props.type = D2D1_RENDER_TARGET_TYPE_DEFAULT;
            props.pixelFormat.format = DXGI_FORMAT_B8G8R8A8_UNORM;
            props.pixelFormat.alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
            props.usage = D2D1_RENDER_TARGET_USAGE_NONE;
            if (SUCCEEDED(g_d2d->CreateDCRenderTarget(&props, &g_textRt))) {
                RECT bindRect = {0, 0, width, height};
                if (SUCCEEDED(g_textRt->BindDC(textDc, &bindRect))) {
                    // Grayscale, the way XAML draws text on composed surfaces.
                    g_textRt->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
                    g_textRt->BeginDraw();
                    g_textRt->Clear(D2D1_COLOR_F{0, 0, 0, 0});
                    textReady = true;
                } else {
                    g_textRt->Release();
                    g_textRt = nullptr;
                }
            }
        }
    }

    {
        Bitmap surface(width, height, width * 4, PixelFormat32bppPARGB, (BYTE*)bits);
        Graphics g(&surface);
        g.SetSmoothingMode(SmoothingModeAntiAlias);
        g.SetPixelOffsetMode(PixelOffsetModeHalf);
        // Gamma-corrected compositing stretches the antialias ramp on glyph
        // edges into a visible grey halo, which reads as thin, washed text.
        g.SetCompositingQuality(CompositingQualityHighQuality);
        // ClearType cannot work on a transparent surface; grayscale AA can.
        // Grid-fitted grayscale AA: ClearType cannot work on an alpha surface,
        // and plain AntiAlias leaves stems off the pixel grid and looks thin.
        g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
        g.Clear(Color(0, 0, 0, 0));
        draw(g, width, height);
    }

    if (textReady) {
        g_textRt->EndDraw();
        // Text sits on top of everything; nothing overdraws it.
        BLENDFUNCTION over = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
        AlphaBlend(memDc, 0, 0, width, height, textDc, 0, 0, width, height, over);
    }
    if (g_textRt) { g_textRt->Release(); g_textRt = nullptr; }
    if (textDc) {
        SelectObject(textDc, oldTextBitmap);
        DeleteDC(textDc);
    }
    if (textBitmap) DeleteObject(textBitmap);

    POINT source = {0, 0};
    SIZE size = {width, height};
    // With `at`, UpdateLayeredWindow moves, resizes and repaints in ONE call -
    // the only tear-free way to animate a layered window's rect.
    RECT rc;
    GetWindowRect(hwnd, &rc);
    POINT position = at ? *at : POINT{rc.left, rc.top};
    BLENDFUNCTION blend = {AC_SRC_OVER, 0, windowAlpha, AC_SRC_ALPHA};

    UpdateLayeredWindow(hwnd, screenDc, &position, &size, memDc, &source, 0,
                        &blend, ULW_ALPHA);

    SelectObject(memDc, oldBitmap);
    DeleteObject(bitmap);
    DeleteDC(memDc);
    ReleaseDC(nullptr, screenDc);
}

// ---------------------------------------------------------------- drawing

// ------------------------------------------------------------------ icons
//
// The silhouettes the Rainmeter skin used, redrawn as paths so they scale: a
// mouse body with the scroll slot punched out of it, and an earbud whose stem
// sits flush with one edge of the head so the outline reads as a single shape.
// The bud is mirrored for the right side. Authored on a 16x16 grid.
static void DrawDeviceIcon(Graphics& g, size_t device, REAL cx, REAL cy, REAL size,
                           const Color& color) {
    GraphicsState state = g.Save();
    g.TranslateTransform(cx - size / 2, cy - size / 2);
    g.ScaleTransform(size / 16.0f, size / 16.0f);

    // The right bud is the left one mirrored, so only one contour is authored.
    if (device == 2) {
        g.TranslateTransform(16.0f, 0.0f);
        g.ScaleTransform(-1.0f, 1.0f);
    }

    // Outlined, not solid: the shapes are stroked so the glass reads through
    // them. The pen rides the same transform, so its width is in grid units.
    Pen pen(color, 1.2f);
    pen.SetLineJoin(LineJoinRound);

    if (device == 0) {
        GraphicsPath body;
        GraphicsPath wheel;
        RoundedRectPath(body, 3.5f, 0.9f, 9.0f, 14.2f, 4.5f);
        RoundedRectPath(wheel, 7.4f, 3.6f, 1.2f, 3.8f, 0.6f);
        g.DrawPath(&pen, &body);
        g.DrawPath(&pen, &wheel);
    } else {
        // One closed contour tracing the outside of head-plus-stem. Two
        // overlapping figures composited their intersection twice and showed a
        // dark seam wherever the ink was translucent, so there is no overlap
        // here to begin with: the outline runs head top-left -> top-right ->
        // bottom-right, along the underside into the stem, round the stem's
        // bottom, and straight back up the flush edge that CloseFigure draws.
        GraphicsPath bud;
        bud.AddArc(3.6f, 1.0f, 7.2f, 7.2f, 180.0f, 90.0f);
        bud.AddArc(5.2f, 1.0f, 7.2f, 7.2f, 270.0f, 90.0f);
        bud.AddArc(5.2f, 2.8f, 7.2f, 7.2f, 0.0f, 90.0f);
        bud.AddLine(8.8f, 10.0f, 7.4f, 10.0f);
        bud.AddLine(7.4f, 10.0f, 7.4f, 10.6f);
        bud.AddArc(4.2f, 9.0f, 3.2f, 3.2f, 0.0f, 90.0f);
        bud.AddArc(3.6f, 9.0f, 3.2f, 3.2f, 90.0f, 90.0f);
        bud.CloseFigure();
        g.DrawPath(&pen, &bud);
        // The driver opening, off the head's centre so it does not read as a
        // donut, and toward the front face rather than the flush edge.
        g.DrawEllipse(&pen, 6.9f, 3.2f, 3.8f, 3.8f);
    }

    g.Restore(state);
}

// A filled lightning bolt, sized by its height and centred on the point.
// haloAlpha > 0 strokes a light outline first, which is what keeps the mark
// readable where it crosses the donut ring - a badge disc behind it read as a
// sticker pasted on top.
static void DrawBolt(Graphics& g, REAL cx, REAL cy, REAL height, const Color& color,
                     BYTE haloAlpha = 0) {
    REAL s = height / 14.0f;
    PointF pts[] = {
        {cx + (6.6f - 4.9f) * s, cy + (0.0f - 7.0f) * s},
        {cx + (0.9f - 4.9f) * s, cy + (8.4f - 7.0f) * s},
        {cx + (4.4f - 4.9f) * s, cy + (8.4f - 7.0f) * s},
        {cx + (3.4f - 4.9f) * s, cy + (14.0f - 7.0f) * s},
        {cx + (9.1f - 4.9f) * s, cy + (5.4f - 7.0f) * s},
        {cx + (5.6f - 4.9f) * s, cy + (5.4f - 7.0f) * s},
    };
    GraphicsPath bolt;
    bolt.AddPolygon(pts, 6);

    if (haloAlpha) {
        Pen halo(Color(haloAlpha, 252, 252, 253), height * 0.30f);
        halo.SetLineJoin(LineJoinRound);
        g.DrawPath(&halo, &bolt);
    }
    SolidBrush brush(color);
    g.FillPath(&brush, &bolt);
}

// Bell curve, for shaping the charging sweep.
static double Gauss(double u, double centre, double width) {
    double d = (u - centre) / width;
    return exp(-d * d);
}

// Shading with black or white pulls the bar toward grey - the muddy look. A
// uniform scale of all three channels leaves hue and HSV saturation untouched
// and only moves value, so the sweep stays as colourful as the bar it crosses.
static Color ScaleValue(const Color& c, double factor, BYTE alpha) {
    auto clamp = [](double v) -> BYTE {
        return (BYTE)(v < 0 ? 0 : (v > 255 ? 255 : v));
    };
    return Color(alpha, clamp(c.GetR() * factor), clamp(c.GetG() * factor),
                 clamp(c.GetB() * factor));
}

// The brightest version of a colour that still has its exact saturation: scale
// up until the strongest channel reaches full.
static Color Lifted(const Color& c, BYTE alpha, double amount = 1.0) {
    BYTE peak = c.GetR();
    if (c.GetG() > peak) peak = c.GetG();
    if (c.GetB() > peak) peak = c.GetB();
    if (!peak) return Color(alpha, 255, 255, 255);
    double full = 255.0 / peak;
    return ScaleValue(c, 1.0 + (full - 1.0) * amount, alpha);
}

// ------------------------------------------------------------------ donut

static void DrawDonut(Graphics& g, size_t index, REAL cx, REAL cy, REAL outer,
                      REAL thickness, const DeviceInfo& dev) {
    REAL radius = (outer - thickness) / 2.0f;

    Pen track(kTrack, thickness);
    g.DrawEllipse(&track, cx - radius, cy - radius, radius * 2, radius * 2);

    if (dev.percent > 0) {
        Color level = LevelColor(dev.percent);
        REAL sweep = (REAL)(360.0 * (dev.percent >= 100 ? 100 : dev.percent) / 100.0);

        Pen pen(level, thickness);
        pen.SetStartCap(LineCapRound);
        pen.SetEndCap(LineCapRound);
        g.DrawArc(&pen, cx - radius, cy - radius, radius * 2, radius * 2, -90.0f, sweep);

        // Charging: a darker band travels along the filled arc, the circular
        // counterpart of the progress-bar sweep. GDI+ has no gradient along an
        // arc, so the band is built from short segments whose alpha follows a
        // sine - fine enough that the steps do not show.
        if (dev.charging && g_glowPhase < 0.72) {
            double t = g_glowPhase / 0.72;
            t = t * t * (3.0 - 2.0 * t);

            // Long band, many steps: a short one with steep falloff ended in a
            // visible hard edge where its alpha jumped away from zero.
            REAL shade = sweep * 0.55f;
            if (shade < 46.0f) shade = 46.0f;
            if (shade > 110.0f) shade = 110.0f;
            REAL head = -90.0f + (REAL)t * (sweep + shade) - shade;
            const int steps = 34;
            for (int i = 0; i < steps; i++) {
                REAL a0 = head + shade * i / steps;
                REAL a1 = head + shade * (i + 1) / steps;
                if (a1 <= -90.0f || a0 >= -90.0f + sweep) continue;
                if (a0 < -90.0f) a0 = -90.0f;
                if (a1 > -90.0f + sweep) a1 = -90.0f + sweep;

                // A bright core between two soft shadows, so the band reads as
                // a raised gloss rolling along the ring rather than a flat
                // patch of either.
                double u = (i + 0.5) / steps;
                // Windowed so both ends of the band reach exactly zero; the
                // gaussians alone still had ~15% alpha at the band's edge,
                // which is what read as a knife cut.
                double window = sin(3.14159265 * u);
                window *= window;
                double dark = (Gauss(u, 0.16, 0.17) + Gauss(u, 0.84, 0.17)) * window;
                double lightAmt = Gauss(u, 0.5, 0.21) * window;

                REAL extent = a1 - a0 + 0.4f;
                if (dark > 0.01) {
                    Pen band(ScaleValue(level, 0.5, (BYTE)(190 * dark)), thickness);
                    g.DrawArc(&band, cx - radius, cy - radius, radius * 2, radius * 2,
                              a0, extent);
                }
                if (lightAmt > 0.01) {
                    Pen band(Lifted(level, (BYTE)(200 * lightAmt)), thickness);
                    g.DrawArc(&band, cx - radius, cy - radius, radius * 2, radius * 2,
                              a0, extent);
                }
            }
        }
    }

    DrawDeviceIcon(g, index, cx, cy, outer * 0.47f,
                   dev.percent < 0 ? kInkFaint : kInk);
}

// The plate is drawn here, not by DWM: only this way can the radius be 16 and
// the edge antialiased. Kept translucent so whatever sits behind shows through.
static void DrawPlateRect(Graphics& g, REAL x, REAL y, REAL w, REAL h, REAL radius,
                          BYTE fillAlpha) {
    GraphicsPath path;
    RoundedRectPath(path, x + 0.5f, y + 0.5f, w - 1.0f, h - 1.0f, radius);

    // Only a faint wash: the composition glass behind supplies the surface.
    SolidBrush fill(Color(fillAlpha, 255, 255, 255));
    g.FillPath(&fill, &path);

    // The shell outline standard shared with the Windhawk surfaces.
    Pen edge(Color(0x33, 0, 0, 0), 1.25f);
    g.DrawPath(&edge, &path);
}

static void DrawPlate(Graphics& g, int width, int height, REAL radius, BYTE fillAlpha) {
    DrawPlateRect(g, 0, 0, (REAL)width, (REAL)height, radius, fillAlpha);
}

static void PaintPill(Graphics& g, int width, int height) {
    DrawPlate(g, width, height, 16.0f, 24);

    REAL cy = (REAL)(height / 2.0);
    // Centre the fixed-width run of donuts, so the margins stay even even if
    // the configured width does not match kPillWidth.
    REAL runW = (REAL)(kDonutSize * (int)g_devices.size() +
                       kDonutGap * ((int)g_devices.size() - 1));
    REAL left = BatterySectionX() + (BatteryW() - runW) / 2.0f;
    for (size_t i = 0; i < g_devices.size(); i++) {
        REAL cx = left + kDonutSize / 2.0f + (REAL)i * (kDonutSize + kDonutGap);
        DrawDonut(g, i, cx, cy, (REAL)kDonutSize, 3.5f, g_devices[i]);
    }
    if (MediaIslandActive()) PaintMediaSection(g, MediaSectionX(), MediaSectionW(), height);
    if (LockIslandActive()) PaintLockSection(g, LockSectionX(), LockSectionW(), height);
    if (AudioIslandActive()) PaintAudioSection(g, AudioSectionX(), AudioSectionW(), height);
}

// The title row is shared by both contents and crossfades between them while
// the rows swipe underneath (see PaintFlyout).
static void PaintFlyoutTitle(Graphics& g, int width, PCWSTR title, float alpha) {
    g_textAlpha = alpha;
    DrawUiText(title, TS_BODY, TXA_LEFT, (REAL)kFlyoutPad, 14,
               (REAL)(width - kFlyoutPad * 2), 22, kInk);
    g_textAlpha = 1.0f;
    Pen divider(Color((BYTE)(34 * alpha + 0.5f), 0, 0, 0), 1.0f);
    g.DrawLine(&divider, (REAL)kFlyoutPad, 47.5f, (REAL)(width - kFlyoutPad), 47.5f);
}

static void PaintBatteryRows(Graphics& g, int width) {
    const REAL textLeft = (REAL)(kFlyoutPad + 26);
    for (size_t i = 0; i < g_devices.size(); i++) {
        const auto& dev = g_devices[i];
        REAL top = (REAL)(kFlyoutHeadH + (int)i * kFlyoutRowH);
        bool offline = dev.percent < 0;

        // Icon first, so a row reads the same way the pill does.
        DrawDeviceIcon(g, i, (REAL)(kFlyoutPad + 9), top + 14, 17.0f,
                       offline ? kInkFaint : kInk);

        REAL textW = (REAL)(width - kFlyoutPad) - textLeft;
        DrawUiText(dev.name.c_str(), TS_BODY, TXA_LEFT, textLeft, top + 2, textW - 92, 24,
                   offline ? kInkSoft : kInk);

        if (offline) {
            DrawUiText(L"연결 끊김", TS_CAPTION, TXA_RIGHT, textLeft, top + 2, textW, 24,
                       kDisconnected);
        } else {
            // The number stays in the default ink; the bar carries the colour.
            wchar_t value[32];
            swprintf_s(value, L"%d%%", dev.percent);
            DrawUiText(value, TS_STRONG, TXA_RIGHT, textLeft, top + 2, textW, 24, kInk);
            // Bolt sits right after the label, so the state is attached to the
            // device rather than floating next to the number.
            if (dev.charging) {
                REAL nameW = MeasureUiText(dev.name.c_str(), TS_BODY);
                DrawBolt(g, textLeft + nameW + 9.0f, top + 14.0f, 12.0f,
                         LevelColor(dev.percent));
            }
        }

        // Level bar beneath the row.
        REAL barY = top + 31;
        REAL barH = 5.0f;
        REAL barW = (REAL)(width - kFlyoutPad) - textLeft;
        GraphicsPath trackPath;
        RoundedRectPath(trackPath, textLeft, barY, barW, barH, barH / 2);
        SolidBrush trackBrush(kTrack);
        g.FillPath(&trackBrush, &trackPath);

        if (dev.percent > 0) {
            Color level = LevelColor(dev.percent);
            REAL filled = barW * (REAL)(dev.percent >= 100 ? 100 : dev.percent) / 100.0f;
            if (filled < barH) filled = barH;

            GraphicsPath fillPath;
            RoundedRectPath(fillPath, textLeft, barY, filled, barH, barH / 2);
            SolidBrush fillBrush(level);
            g.FillPath(&fillBrush, &fillPath);

            // Charging: the classic progress-bar shine, a soft band of light
            // travelling along the filled part. Clipped to the fill so it
            // keeps the bar's rounded ends.
            // The sweep runs over the first part of the cycle and rests for the
            // remainder, eased at both ends. A constant-speed band looping
            // straight back round looked cheap.
            if (dev.charging && g_glowPhase < 0.72) {
                double t = g_glowPhase / 0.72;
                t = t * t * (3.0 - 2.0 * t);

                REAL band = filled * 0.6f;
                if (band < 26.0f) band = 26.0f;
                REAL x = textLeft - band + (REAL)t * (filled + band * 2.0f);

                // Bright core flanked by soft shadow: the pair gives the band
                // depth, where either alone looked like a flat patch. Both are
                // the bar's own colour at a different value, so nothing greys
                // out as it passes.
                // The bar is only 5px tall, so a deep shadow reads as a dirty
                // smudge rather than depth: here the light does the work and
                // the shade is only a hint. Darkening a saturated orange all
                // the way to half value turns it brown, which is what looked
                // muddy on the thin bar even though the hue was intact.
                Color deep = ScaleValue(level, 0.74, 120);
                Color lift = Lifted(level, 185, 0.6);
                Color clear = ScaleValue(level, 0.9, 0);
                RectF bandRect(x, barY - 1.0f, band, barH + 2.0f);
                LinearGradientBrush shine(bandRect, Color(0, 0, 0, 0),
                                          Color(0, 0, 0, 0),
                                          LinearGradientModeHorizontal);
                Color stops[] = {clear, deep, lift, deep, clear};
                REAL positions[] = {0.0f, 0.24f, 0.5f, 0.76f, 1.0f};
                shine.SetInterpolationColors(stops, positions, 5);

                // Intersect and restore: replacing the clip here would throw
                // away the reveal mask.
                GraphicsState clipState = g.Save();
                g.SetClip(&fillPath, CombineModeIntersect);
                g.FillRectangle(&shine, bandRect);
                g.Restore(clipState);
            }
        }
    }

}

// Each content has its own natural size; the lock tiles need far less than a
// device list. While contents swipe, the panel eases from one size to the
// other on the same curve the rows travel on.
static int ContentW(FlyoutContent c) { return c == FC_LOCK ? LockFlyoutW() : kFlyoutW; }
static int ContentH(FlyoutContent c) {
    if (c == FC_AUDIO) return AudioFlyoutH();
    if (c == FC_LOCK) return LockFlyoutH();
    if (c == FC_MEDIA) return MediaFlyoutH();
    return kFlyoutH;
}
// Ease-out exponential: most of the travel happens in the first third, then
// it settles crisply - snappier than the cubic, with no overshoot.
static float SwipeEase() {
    if (g_swipe >= 1.0f) return 1.0f;
    return 1.0f - powf(2.0f, -10.0f * g_swipe);
}
static int LerpInt(int a, int b, float t) { return (int)(a + (b - a) * t + 0.5f); }
static int FlyoutW() {
    return g_swiping ? LerpInt(ContentW(g_swipeFrom), ContentW(g_flyoutContent), SwipeEase())
                     : ContentW(g_flyoutContent);
}
static int FlyoutH() {
    return g_swiping ? LerpInt(ContentH(g_swipeFrom), ContentH(g_flyoutContent), SwipeEase())
                     : ContentH(g_flyoutContent);
}

// Left edge of the section a content belongs to; the swipe direction follows it.
static int ContentPillLeft(FlyoutContent c) {
    if (c == FC_AUDIO) return AudioSectionX();
    if (c == FC_LOCK) return LockSectionX();
    if (c == FC_MEDIA) return MediaSectionX();
    return BatterySectionX();
}

// The shared flyout: plate, then whichever island's content is current. The
// window never moves during the reveal - the panel slides inside it and the
// window's own edge does the masking (moving the window tore glass and
// artwork apart). During a content switch the plate stays and the two contents
// swipe across inside it, clipped to the plate.
static void PaintFlyout(Graphics& g, int /*windowWidth*/, int /*windowHeight*/) {
    int height = FlyoutH();
    int width = FlyoutW();
    if (fabsf(g_slideDy) >= (float)height) return;   // still fully behind the mask

    // Plate origin inside the window, plus the reveal slide.
    float ox = g_plateX, oy = g_plateY + g_slideDy;
    GraphicsState slide = g.Save();
    g.TranslateTransform(ox, oy);
    D2D1_MATRIX_3X2_F shift = {1, 0, 0, 1, ox, oy};
    if (g_textRt) g_textRt->SetTransform(&shift);

    DrawPlate(g, width, height, 16.0f, 32);

    // Content is drawn at a horizontal offset; during a swipe the outgoing
    // and incoming contents share the frame, clipped to the plate so they
    // enter and leave at its edges rather than beyond them.
    // Each content is laid out at its own natural width and kept centred in
    // the panel, so it does not stretch while the panel is resizing around it.
    auto paintContentAt = [&](FlyoutContent content, float dx) {
        int cw = ContentW(content);
        dx += (float)(width - cw) / 2.0f;
        GraphicsState st = g.Save();
        g.TranslateTransform(dx, 0.0f);
        D2D1_MATRIX_3X2_F m = {1, 0, 0, 1, ox + dx, oy};
        if (g_textRt) g_textRt->SetTransform(&m);
        if (content == FC_AUDIO) PaintAudioRows(g, cw);
        else if (content == FC_LOCK) PaintLockRows(g, cw);
        else if (content == FC_MEDIA) PaintMediaRows(g, cw);
        else PaintBatteryRows(g, cw);
        g.Restore(st);
        if (g_textRt) g_textRt->SetTransform(&shift);
    };

    auto titleOf = [](FlyoutContent c) -> PCWSTR {
        if (c == FC_AUDIO) return L"출력 장치";
        if (c == FC_LOCK) return L"Lock 키";
        if (c == FC_MEDIA) return L"미디어";
        return L"배터리";
    };

    if (!g_swiping) {
        if (g_flyoutContent != FC_MEDIA) PaintFlyoutTitle(g, width, titleOf(g_flyoutContent), 1.0f);
        paintContentAt(g_flyoutContent, 0.0f);
    } else {
        // The outgoing content leaves toward -dir, the incoming one arrives
        // from +dir, on the same curve the panel resizes on.
        float p = SwipeEase();
        float outDx = -g_swipeDir * p * (float)width;
        float inDx = g_swipeDir * (1.0f - p) * (float)width;

        // The title crossfades in place; only the rows travel, so the clip
        // starts just under the divider and the title area stays untouched.
        PaintFlyoutTitle(g, width, titleOf(g_swipeFrom), 1.0f - p);
        PaintFlyoutTitle(g, width, titleOf(g_flyoutContent), p);
        const float rowsTop = (float)kFlyoutHeadH - 6.0f;
        RectF clipRect(1.0f, rowsTop, (float)width - 2.0f, (float)height - rowsTop - 1.0f);
        g.SetClip(clipRect, CombineModeIntersect);
        D2D1_RECT_F textClip = {1.0f, rowsTop, (float)width - 1.0f, (float)height - 1.0f};
        if (g_textRt) g_textRt->PushAxisAlignedClip(textClip, D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
        paintContentAt(g_swipeFrom, outDx);
        paintContentAt(g_flyoutContent, inDx);
        if (g_textRt) g_textRt->PopAxisAlignedClip();
        g.ResetClip();
    }

    g.Restore(slide);
    if (g_textRt) {
        D2D1_MATRIX_3X2_F identity = {1, 0, 0, 1, 0, 0};
        g_textRt->SetTransform(&identity);
    }
}

static void RenderPill() {
    if (!g_pill) return;
    POINT at = {PillLeft(), PillTop()};
    PresentLayered(g_pill, PillW(), PillH(), 255, PaintPill, &at);
}

// The pill's right edge is the fixed one everywhere but the free top-left
// anchor: docked it hangs off the dock box, anchored bottom-right off the
// monitor corner.
static bool PillRightAnchored() {
    return !(g_settings.freeMode && (!g_settings.freeAnchorBR || g_settings.freeFromLeft));
}

// The width the pill can grow to (media text at its maximum).
static int PillMaxW() {
    return PillW() + (MediaIslandActive() ? MediaTextMaxW() - MediaTextW() : 0);
}

// The glass window stays at the pill's MAXIMUM rect (anchored on the fixed
// edge) and only its visuals follow the plate, so an animated width is a
// single compositor change per frame instead of a window move that tears.
static void LayoutPillGlass() {
    if (!g_pillGlass.hwnd) return;
    int maxW = PillMaxW(), w = PillW(), h = PillH(), top = PillTop();
    int left = PillRightAnchored() ? PillLeft() + w - maxW : PillLeft();
    static RECT last = {};
    RECT rect = {left, top, left + maxW, top + h};
    if (memcmp(&rect, &last, sizeof(RECT)) != 0 || !IsWindowVisible(g_pillGlass.hwnd)) {
        last = rect;
        MoveBlurWindow(g_pillGlass, left, top, maxW, h, g_pill);
    }
    SetBlurRect(g_pillGlass, (float)(PillRightAnchored() ? maxW - w : 0), 0.0f, w, h);
}

static void RenderFlyout(BYTE alpha) {
    if (g_flyout) PresentLayered(g_flyout, kFlyoutWinW, kFlyoutWinH, alpha, PaintFlyout);
}

// ------------------------------------------------------ visibility guard
//
// The island must appear and disappear together with the taskbar. It lives in
// the shell's notification band, so nothing does that for it: without this it
// stayed drawn over fullscreen games, and it also vanished during Alt+Tab
// because the switcher covers the screen while the taskbar stays put.
//
// The taskbar itself is therefore the reference. The island hides when:
//  * the taskbar is gone - hidden, DWM-cloaked, or slid off screen by
//    auto-hide; or
//  * something is genuinely fullscreen on the island's monitor, which is what
//    pushes the taskbar behind it. Shell surfaces and the Alt+Tab switcher are
//    excluded from that test, since they cover the screen without displacing
//    the taskbar.

typedef HRESULT(WINAPI* pSHQueryUserNotificationState)(int*);

static int ShellNotificationState() {
    static pSHQueryUserNotificationState query = nullptr;
    static bool resolved = false;
    if (!resolved) {
        resolved = true;
        if (HMODULE shell = LoadLibraryW(L"shell32.dll")) {
            query = (pSHQueryUserNotificationState)GetProcAddress(shell, "SHQueryUserNotificationState");
        }
    }
    if (!query) return 0;

    int state = 0;
    if (FAILED(query(&state))) return 0;
    return state;
}

// Windows that legitimately cover the screen without hiding the taskbar.
static bool IsShellOrSwitcherClass(PCWSTR cls) {
    static PCWSTR const kNames[] = {
        L"Shell_TrayWnd", L"Shell_SecondaryTrayWnd", L"Progman", L"WorkerW",
        L"Windows.UI.Core.CoreWindow", L"XamlExplorerHostIslandWindow",
        L"MultitaskingViewFrame", L"TaskSwitcherWnd", L"ForegroundStaging",
        L"Shell_InputSwitchTopLevelWindow", L"Shell_InputSwitchDismissOverlay",
    };
    for (PCWSTR name : kNames) {
        if (!_wcsicmp(cls, name)) return true;
    }
    return false;
}

static HMONITOR IslandMonitor() {
    POINT point = {PillLeft() + 4, PillTop() + 4};
    return MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
}

static bool TaskbarPresent() {
    HWND taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!taskbar || !IsWindowVisible(taskbar)) return false;

    int cloaked = 0;
    if (SUCCEEDED(DwmGetWindowAttribute(taskbar, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) &&
        cloaked) {
        return false;
    }

    // Auto-hide parks the taskbar just off the edge; treat that as gone.
    RECT bar;
    if (!GetWindowRect(taskbar, &bar)) return false;
    MONITORINFO info = {sizeof(info)};
    HMONITOR monitor = MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST);
    if (!GetMonitorInfoW(monitor, &info)) return true;

    RECT overlap;
    if (!IntersectRect(&overlap, &bar, &info.rcMonitor)) return false;
    return (overlap.bottom - overlap.top) >= 4;
}

// Keeping the island directly above the taskbar.
//
// Sampling what was topmost along the bar - the earlier approach, kept below as
// dead code for reference - answered the wrong question twice over. A shell
// surface opening over the bar (the tray input-language chooser, a jump list, a
// thumbnail preview) is not an app burying the taskbar, yet it made the island
// hide. And when the taskbar itself won the z-fight the island declared itself
// "not on screen" and hid for good, which is what happened after the shell put
// its bar back on top of us.
//
// Subordination to the taskbar is therefore expressed as: the same visibility,
// the same cloak state, the same auto-hide placement - and directly above it in
// z-order, re-asserted whenever something else takes that spot.
static void PinAboveTaskbar() {
    if (!g_pill || !IsWindowVisible(g_pill)) return;
    RECT rc;
    if (!GetWindowRect(g_pill, &rc)) return;
    POINT centre = {(rc.left + rc.right) / 2, (rc.top + rc.bottom) / 2};
    HWND hit = WindowFromPoint(centre);
    HWND root = hit ? GetAncestor(hit, GA_ROOT) : nullptr;
    if (root == g_pill || root == g_pillGlass.hwnd) return;   // already ours

    // A shell surface legitimately covering the pill is left alone: fighting it
    // would put the island on top of an open flyout. The taskbar itself is not
    // in that category - being above it is the whole point.
    if (root) {
        wchar_t cls[96] = {};
        GetClassNameW(root, cls, 96);
        if (IsShellOrSwitcherClass(cls) &&
            _wcsicmp(cls, L"Shell_TrayWnd") != 0 &&
            _wcsicmp(cls, L"Shell_SecondaryTrayWnd") != 0) {
            return;
        }
    }

    // Glass first, then the content over it. Position, size, activation and the
    // owner chain are all left untouched.
    const UINT flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
    if (g_pillGlass.hwnd) SetWindowPos(g_pillGlass.hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
    SetWindowPos(g_pill, HWND_TOPMOST, 0, 0, 0, 0, flags);
    static HWND lastLoser = nullptr;
    if (root != lastLoser) {
        lastLoser = root;
        wchar_t rootCls[96] = {};
        if (root) GetClassNameW(root, rootCls, 96);
        RECT pr = rc;
        FileLog(L"pin: covered by %p (%s); pill rect %d,%d-%d,%d vis=%d",
                root, rootCls, pr.left, pr.top, pr.right, pr.bottom,
                IsWindowVisible(g_pill));
    }
}

// Retained for reference only: the sampler this replaced.
[[maybe_unused]] static bool UnusedTaskbarOnTop(HWND taskbar) {
    RECT bar;
    if (!GetWindowRect(taskbar, &bar)) return false;
    LONG y = (bar.top + bar.bottom) / 2;
    LONG width = bar.right - bar.left;
    if (width <= 0) return false;

    static const double kSamples[] = {0.08, 0.3, 0.5, 0.7, 0.92};
    for (double fraction : kSamples) {
        POINT point = {bar.left + (LONG)(width * fraction), y};
        HWND hit = WindowFromPoint(point);
        if (!hit) continue;
        HWND root = GetAncestor(hit, GA_ROOT);
        // Our own surfaces sit inside the bar's rect. They say nothing about
        // whether the taskbar is buried, so they are skipped rather than
        // counted as an occluder.
        if (root == g_pill || root == g_flyout ||
            root == g_pillGlass.hwnd || root == g_flyoutGlass.hwnd) {
            continue;
        }
        if (root == taskbar) return true;

        // Shell surfaces that open over the bar - the tray input-language
        // chooser, jump lists, the Alt+Tab switcher - are not apps burying the
        // taskbar, so they say nothing either way. Without this the island
        // vanished while the language flyout was open.
        wchar_t hitClass[96] = {};
        GetClassNameW(root, hitClass, 96);
        if (IsShellOrSwitcherClass(hitClass)) continue;
    }
    return false;
}


// Is anything covering this monitor, whether or not it has focus?
//
// The foreground window alone is not enough, and that gap is exactly what the
// discarded taskbar sampler existed to cover: alt-tabbing out of a fullscreen
// game moves focus to an ordinary window while the game keeps covering the
// screen. Asking the question of every top-level window answers it directly
// without the sampler's flaw of treating shell flyouts - and the taskbar itself
// - as occluders.
struct FullscreenScan {
    RECT monitor;
    HMONITOR handle;
    bool found;
};

static BOOL CALLBACK FullscreenScanProc(HWND hwnd, LPARAM param) {
    FullscreenScan* scan = (FullscreenScan*)param;

    if (hwnd == g_pill || hwnd == g_flyout ||
        hwnd == g_pillGlass.hwnd || hwnd == g_flyoutGlass.hwnd) return TRUE;
    if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return TRUE;

    // Cloaked windows are not on screen even though they are "visible": every
    // suspended UWP app would otherwise read as a fullscreen occluder.
    int cloaked = 0;
    if (SUCCEEDED(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked) {
        return TRUE;
    }

    wchar_t cls[96] = {};
    GetClassNameW(hwnd, cls, 96);
    // The desktop, the shell surfaces and the task switcher all cover the
    // screen at times without burying the taskbar.
    if (IsShellOrSwitcherClass(cls)) return TRUE;

    if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != scan->handle) return TRUE;

    // Click-through overlays - a desktop pet, crosshairs, an on-screen
    // annotation layer - span a monitor without being in front of anything a
    // user can see; games never carry these styles. A WinUI XamlWindow pet
    // on the left monitor used to hide the island every time it redrew.
    LONG exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
    if (exStyle & WS_EX_TRANSPARENT) return TRUE;
    // Deliberately NOT excluded: the Snipping Tool capture overlay (class
    // XamlWindow, one per monitor, TOPMOST|TOOLWINDOW). While it covers the
    // screen the island should be hidden too - that is the correct reading.
    if ((exStyle & WS_EX_NOACTIVATE) && (exStyle & WS_EX_TOOLWINDOW)) return TRUE;

    // An invisible layered window covers nothing. Dismiss overlays - the
    // click-outside catcher behind a flyout - are built exactly this way.
    BYTE alpha = 255;
    DWORD layeredFlags = 0;
    if (GetWindowLongW(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED &&
        GetLayeredWindowAttributes(hwnd, nullptr, &alpha, &layeredFlags) &&
        (layeredFlags & LWA_ALPHA) && alpha == 0) {
        return TRUE;
    }

    RECT rc;
    if (!GetWindowRect(hwnd, &rc)) return TRUE;
    // Covering this monitor and not much more. A game is monitor-sized; a
    // dismiss overlay spans the whole virtual desktop, which is how the input
    // switcher's overlay (-3480,-918 to 3440,1898 here) hid the island.
    const LONG kSlack = 16;
    if (rc.left <= scan->monitor.left && rc.top <= scan->monitor.top &&
        rc.right >= scan->monitor.right && rc.bottom >= scan->monitor.bottom &&
        scan->monitor.left - rc.left <= kSlack &&
        scan->monitor.top - rc.top <= kSlack &&
        rc.right - scan->monitor.right <= kSlack &&
        rc.bottom - scan->monitor.bottom <= kSlack) {
        static HWND lastLogged = nullptr;
        if (hwnd != lastLogged) {   // the scan runs 4x a second; log a NEW occluder only
            lastLogged = hwnd;
            FileLog(L"occluder %p (%s) rect %d,%d-%d,%d ex=%08X style=%08X alpha=%d", hwnd, cls,
                    rc.left, rc.top, rc.right, rc.bottom, (unsigned)exStyle,
                    (unsigned)GetWindowLongW(hwnd, GWL_STYLE), (int)alpha);
        }
        scan->found = true;
        return FALSE;   // one is enough
    }
    return TRUE;
}

static bool FullscreenOnIslandMonitor() {
    HMONITOR monitor = IslandMonitor();
    MONITORINFO info = {sizeof(info)};
    if (!GetMonitorInfoW(monitor, &info)) return false;

    FullscreenScan scan = {info.rcMonitor, monitor, false};
    EnumWindows(FullscreenScanProc, (LPARAM)&scan);
    return scan.found;
}

// The island follows the taskbar only while it lives on the taskbar's monitor.
// Parked on another monitor (free mode) it has its own life: what happens on
// the main screen - a fullscreen game, an exclusive D3D app - is none of its
// business, and only a window covering ITS monitor hides it.
static bool IslandSharesTaskbarMonitor() {
    HWND taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!taskbar) return false;
    return MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST) == IslandMonitor();
}

static bool ShouldHideForFullscreen() {
    // Which of the two reasons fired, logged once per change, so a wrong hide
    // can be attributed instead of guessed at.
    const bool withTaskbar = IslandSharesTaskbarMonitor();
    HWND taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (withTaskbar && (!taskbar || !TaskbarPresent())) return true;
    // Fully subordinate to the taskbar: if it is not the thing on screen, the
    // island is not either. The older heuristics stay as a backstop for the
    // case where something transparent to hit-testing covers the bar.
    (void)taskbar;   // z-order is handled by PinAboveTaskbar, not by hiding
    // Logged only on a change of verdict: this runs four times a second.
    static int lastReason = -1;
    int reason = 0;
    const int notificationState = ShellNotificationState();
    // QUNS_BUSY (2) is not a fullscreen guarantee. The Start menu reports it
    // while its initial surface is open, which used to hide the island until
    // Search changed the shell state. QUNS_APP (7) is equally advisory. Normal
    // borderless fullscreen is handled by the monitor-sized window scan below;
    // only the unambiguous D3D-exclusive and presentation states stand alone.
    // The shell state is global, so it only counts on the taskbar's monitor.
    if (withTaskbar && (notificationState == 3 || notificationState == 4)) reason = 1;
    else if (FullscreenOnIslandMonitor()) reason = 2;
    if (reason != lastReason) {
        lastReason = reason;
        FileLog(reason == 1 ? L"hide reason: shell notification state"
                            : reason == 2 ? L"hide reason: fullscreen window"
                                          : L"no hide reason");
    }
    return reason != 0;
}

static bool g_hiddenForFullscreen = false;

static void UpdateFullscreenState() {
    bool hide = ShouldHideForFullscreen();
    if (hide == g_hiddenForFullscreen) return;
    g_hiddenForFullscreen = hide;

    if (hide) {
        // Collapse first: a flyout left mid-animation would pop back on return.
        g_reveal = 0.0;
        g_revealTarget = false;
        g_swiping = false;
        if (g_pill) KillTimer(g_pill, IDT_FADE);
        if (g_flyout) ShowWindow(g_flyout, SW_HIDE);
        HideBlurWindow(g_flyoutGlass);
        HideBlurWindow(g_pillGlass);
        if (g_pill) ShowWindow(g_pill, SW_HIDE);
        FileLog(L"hidden with taskbar");
    } else {
        if (g_pill) {
            SetWindowPos(g_pill, nullptr, PillLeft(), PillTop(), PillW(), PillH(),
                         SWP_NOZORDER | SWP_NOACTIVATE);
            LayoutPillGlass();
            ShowWindow(g_pill, SW_SHOWNOACTIVATE);
            RenderPill();
            PinAboveTaskbar();
        }
        FileLog(L"shown with taskbar");
    }
}

// ---------------------------------------------------------------- reveal

// Where the flyout sits: centred on the island GROUP - both pills together,
// or the battery pill alone when the audio island is off - so it opens at the
// same spot whichever pill the pointer came from. Clamped to the monitor with
// the usual 8px margin, which is what puts it against a screen edge. Called
// only when it opens from closed: while it stays open the x is kept.
// Centred on the widgets that HAVE a flyout - everything right of the media
// player - so the panel does not drift left with a long track name.
static int ComputeFlyoutCX() {
    // The media panel hangs off the island's left edge - wherever that is,
    // since the pill's width follows the track name.
    if (g_flyoutContent == FC_MEDIA) return PillLeft() + kFlyoutWinW / 2;
    int left = PillLeft() + (MediaIslandActive() ? LockSectionX() : 0);
    int right = PillLeft() + PillW();
    return (left + right) / 2;
}

// Left edge for a panel of the given width: centred on the remembered centre,
// then clamped. A resize therefore grows and shrinks about the centre - or,
// against a screen edge, away from that edge.
static int FlyoutXFor(int w) {
    int x = g_flyoutCX - w / 2;
    MONITORINFO info = {sizeof(info)};
    if (GetMonitorInfoW(IslandMonitor(), &info)) {
        const RECT& work = info.rcWork;
        if (x + w > work.right - 8) x = work.right - 8 - w;
        if (x < work.left + 8) x = work.left + 8;
    }
    return x;
}

static void ApplyReveal() {
    if (!g_flyout) return;
    double e = Eased();

    static bool primed = false;   // first frame laid out but not yet shown
    if (e <= 0.001) {
        ShowWindow(g_flyout, SW_HIDE);
        HideBlurWindow(g_flyoutGlass);
        primed = false;
        return;
    }

    // Both windows sit still at the resting rect for the whole animation. Its
    // bottom edge is the mask line - the pills plus the clearance the panel
    // keeps above them - so anything still below has simply not entered the
    // window yet. Only what is drawn inside moves.
    int h = FlyoutH();
    int w = FlyoutW();
    int x = FlyoutXFor(kFlyoutWinW);
    int restY = PillTop() - kFlyoutGap - kFlyoutWinH;
    g_flyoutBelow = false;
    if (g_settings.freeMode) {
        // Stay on the island's monitor: below the pills when there is no
        // room above, sliding out downwards.
        MONITORINFO info = {sizeof(info)};
        if (GetMonitorInfoW(IslandMonitor(), &info) && restY < info.rcWork.top + 8) {
            restY = PillTop() + PillH() + kFlyoutGap;
            g_flyoutBelow = true;
        }
    }
    g_slideDy = (float)((1.0 - e) * h);
    if (g_flyoutBelow) g_slideDy = -g_slideDy;

    // The plate hugs the window edge that faces the pill and is centred
    // across; a size change grows it away from the pill and about the centre.
    g_plateX = (float)((kFlyoutWinW - w) / 2);
    g_plateY = g_flyoutBelow ? 0.0f : (float)(kFlyoutWinH - h);

    // The windows are only laid out when their rect actually changes.
    static RECT lastRect = {};
    RECT rect = {x, restY, x + kFlyoutWinW, restY + kFlyoutWinH};
    bool visible = IsWindowVisible(g_flyout) != FALSE;

    // Opening from hidden takes two frames on purpose. Showing a window
    // presents whatever it last held - the closing animation's final frame,
    // or the full-size glass from creation - before the new offsets and
    // bitmap land (composition changes commit only once this thread pumps),
    // which read as the panel jumping in from somewhere else. So the first
    // frame moves, sizes, paints and positions the glass while both windows
    // stay hidden; the next frame shows them, already correct.
    if (!visible && !primed) {
        lastRect = rect;
        SetWindowPos(g_flyout, nullptr, x, restY, kFlyoutWinW, kFlyoutWinH,
                     SWP_NOZORDER | SWP_NOACTIVATE);
        if (g_flyoutGlass.hwnd)
            SetWindowPos(g_flyoutGlass.hwnd, nullptr, x, restY, kFlyoutWinW, kFlyoutWinH,
                         SWP_NOZORDER | SWP_NOACTIVATE);
        SetBlurOpacity(g_flyoutGlass, 1.0f);
        SetBlurRect(g_flyoutGlass, g_plateX, g_plateY + g_slideDy, w, h);
        RenderFlyout(255);
        primed = true;
        return;
    }
    // Window first, plate second: MoveBlurWindow sizes the glass visuals to
    // the whole window, so the plate rect must be set after it - otherwise a
    // moved panel (the island grew with a long track name) showed the glass
    // running to the window's edge with a square corner.
    if (!visible || memcmp(&rect, &lastRect, sizeof(RECT)) != 0) {
        lastRect = rect;
        MoveBlurWindow(g_flyoutGlass, x, restY, kFlyoutWinW, kFlyoutWinH, g_flyout);
        SetWindowPos(g_flyout, nullptr, x, restY, kFlyoutWinW, kFlyoutWinH,
                     SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
    SetBlurOpacity(g_flyoutGlass, 1.0f);
    SetBlurRect(g_flyoutGlass, g_plateX, g_plateY + g_slideDy, w, h);
    RenderFlyout(255);
}

// The pulse only costs anything while something is actually charging, so the
// timer is started and stopped with that state instead of running always.
static void SyncGlowTimer(HWND hwnd) {
    bool wanted = AnyCharging();
    if (wanted == g_glowRunning) return;
    g_glowRunning = wanted;
    if (wanted) {
        SetTimer(hwnd, IDT_GLOW, 50, nullptr);
    } else {
        KillTimer(hwnd, IDT_GLOW);
        g_glowPhase = 0.0;
    }
}

// Opens the shared flyout showing one island's content. If it is already
// open with the other content, the window stays put and the content
// crossfades: old rows out, new rows in, the plate untouched.
static void OpenSharedFlyout(FlyoutContent content) {
    if (!g_pill) return;
    KillTimer(g_pill, IDT_LINGER);

    bool open = g_reveal > 0.001 && g_revealTarget;
    if (open) {
        if (content == g_flyoutContent) return;
        if (content == FC_MEDIA || g_flyoutContent == FC_MEDIA) {
            // The media panel is a different panel in a different place (no
            // header, left-aligned): no swipe across - drop and rise there.
            g_swiping = false;
            KillTimer(g_pill, IDT_FADE);
            g_flyoutContent = content;
            g_aHoverRow = -1;
            g_reveal = 0.0;
            ApplyReveal();
            g_flyoutCX = ComputeFlyoutCX();
            g_revealTarget = true;
            SetTimer(g_pill, IDT_REVEAL, 12, nullptr);
            return;
        }
        if (g_swiping && content == g_swipeFrom) {
            // Went back mid-swipe: run the same swipe in reverse from here.
            g_swipeFrom = g_flyoutContent;
            g_flyoutContent = content;
            g_swipe = 1.0f - g_swipe;
            g_swipeDir = -g_swipeDir;
        } else {
            // The new content comes in from the side its pill is on.
            g_swipeDir = ContentPillLeft(content) > ContentPillLeft(g_flyoutContent) ? 1 : -1;
            g_swipeFrom = g_flyoutContent;
            g_flyoutContent = content;
            g_swipe = 0.0f;
            g_swiping = true;
            g_aHoverRow = -1;
            // The size now eases toward the new content's frame by frame
            // (see the IDT_FADE timer); the bottom edge stays put.
            ApplyReveal();
        }
        SetTimer(g_pill, IDT_FADE, 12, nullptr);
        return;
    }

    // Closed, or still sliding away: (re)open with this content straight away.
    if (g_swiping) {
        g_swiping = false;
        KillTimer(g_pill, IDT_FADE);
    }
    // Reopening while the old panel is still sliding away: if the new content
    // lives elsewhere (media panel at the left vs. the list panels on the
    // right), drop the old one at once so the position is recomputed - or
    // the new content would rise where the old panel was.
    bool wasMedia = (g_flyoutContent == FC_MEDIA), isMedia = (content == FC_MEDIA);
    g_flyoutContent = content;
    g_aHoverRow = -1;
    if (g_reveal > 0.001 && wasMedia != isMedia) {
        g_reveal = 0.0;
        ApplyReveal();
    }
    if (g_reveal <= 0.001) g_flyoutCX = ComputeFlyoutCX();
    g_revealTarget = true;
    SetTimer(g_pill, IDT_REVEAL, 12, nullptr);
}

static void SetRevealTarget(HWND timerHost, bool open) {
    if (open) {
        OpenSharedFlyout(FC_BATTERY);
        return;
    }
    g_revealTarget = false;
    SetTimer(timerHost, IDT_REVEAL, 12, nullptr);
}

// Closing is delayed a moment so moving the pointer from the pill up into the
// flyout does not dismiss it on the way.
static void ScheduleClose(HWND hwnd) {
    SetTimer(hwnd, IDT_LINGER, 220, nullptr);
}

static LRESULT CALLBACK FlyoutWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
    case WM_MOUSEMOVE:
        if (!g_flyoutTracking) {
            TRACKMOUSEEVENT track = {sizeof(track), TME_LEAVE, hwnd, 0};
            TrackMouseEvent(&track);
            g_flyoutTracking = true;
        }
        g_pointerInFlyout = true;
        if (!g_swiping) {
            int px = GET_X_LPARAM(lParam) - (int)g_plateX, py = GET_Y_LPARAM(lParam) - (int)g_plateY;
            if (g_flyoutContent == FC_AUDIO) AudioFlyoutMouseMove(py);
            else if (g_flyoutContent == FC_LOCK) LockFlyoutMouseMove(px, py);
            else if (g_flyoutContent == FC_MEDIA) MediaFlyoutMouseMove(px, py);
        }
        return 0;
    case WM_MOUSELEAVE:
        g_flyoutTracking = false;
        g_pointerInFlyout = false;
        AudioFlyoutLeave();
        MediaFlyoutLeave();
        if (g_pill) ScheduleClose(g_pill);
        return 0;
    case WM_LBUTTONDOWN:
        if (g_flyoutContent == FC_MEDIA && !g_swiping)
            MediaFlyoutButtonDown(GET_X_LPARAM(lParam) - (int)g_plateX, GET_Y_LPARAM(lParam) - (int)g_plateY);
        return 0;
    case WM_LBUTTONUP:
        {
            int px = GET_X_LPARAM(lParam) - (int)g_plateX, py = GET_Y_LPARAM(lParam) - (int)g_plateY;
            if (g_flyoutContent == FC_AUDIO && !g_swiping) AudioFlyoutClick(py);
            if (g_flyoutContent == FC_LOCK && !g_swiping) LockFlyoutClick(px, py);
            if (g_flyoutContent == FC_MEDIA && !g_swiping) MediaFlyoutClick(px, py);
        }
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

// The pill's width follows its contents (the media text is as wide as the
// track name); this re-lays the windows in place, keeping the flyout open.
static void RelayoutPill() {
    if (!g_pill) return;
    LayoutPillGlass();
    RenderPill();   // moves + resizes + paints the pill in one call
    if (g_reveal > 0.0) {
        g_flyoutCX = ComputeFlyoutCX();
        ApplyReveal();
    }
}

static LRESULT CALLBACK PillWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {

    case APP_WM_MEDIA:
        MediaRefreshUi(hwnd);
        return 0;

    case WM_DISPLAYCHANGE:
    case WM_SETTINGCHANGE:
        // Monitors re-arranged (also fired late in a boot): follow the anchor.
        if (g_settings.freeMode && !g_dragging) RelayoutPill();
        return 0;

    case APP_WM_SETTINGS:
        LoadSettings();
        ApplyWindowLook(hwnd);
        RepositionIslands();
        return 0;

    case APP_WM_AUDIO:
        if (RefreshAudio()) AudioAfterVolumeChange();
        return 0;

    case WM_RBUTTONUP: {
        int px = GET_X_LPARAM(lParam);
        if (SectionAt(px) == FC_MEDIA) {
            POINT screen;
            GetCursorPos(&screen);
            MediaShowContextMenu(hwnd, screen);
        }
        return 0;
    }

    case WM_LBUTTONDOWN: {
        int px = GET_X_LPARAM(lParam), py = GET_Y_LPARAM(lParam);
        if (SectionAt(px) == FC_MEDIA) {
            if (MediaHandleButtonDown(px - MediaSectionX(), py)) SetCapture(hwnd);
            return 0;   // a click on the player itself does nothing (as configured)
        }
        if (SectionAt(px) == FC_AUDIO && AudioHandleButtonDown(px - AudioSectionX(), py)) {
            SetCapture(hwnd);
            return 0;
        }
        if (!g_settings.freeMode || !g_settings.dragToMove) return 0;
        g_dragArmed = true;
        g_dragging = false;
        GetCursorPos(&g_dragStart);
        g_dragOrigin = {PillLeft(), PillTop()};
        SetCapture(hwnd);
        return 0;
    }

    case WM_LBUTTONUP:
        if (MediaButtonPressed()) {
            MediaHandleButtonUp(GET_X_LPARAM(lParam) - MediaSectionX(), GET_Y_LPARAM(lParam));
            ReleaseCapture();
            return 0;
        }
        if (AudioVolumeDragActive()) {
            AudioEndVolumeDrag();
            ReleaseCapture();
            return 0;
        }
        if (g_dragArmed) {
            g_dragArmed = false;
            ReleaseCapture();   // -> WM_CAPTURECHANGED persists the drag
        }
        return 0;

    case WM_CAPTURECHANGED:
        AudioEndVolumeDrag();
        // Every way a drag can end lands here - button up, or the capture
        // taken away mid-drag by another window. Persisting here, not in
        // WM_LBUTTONUP, is what makes a dragged spot survive when the
        // release never reached us (which is how a moved island came back at
        // the settings position after the next host start).
        g_dragArmed = false;
        if (g_dragging) {
            g_dragging = false;
            {
                int left = PillLeft(), top = PillTop();
                if (SnapToEdges(left, top)) {
                    SetFreePositionFromRect(left, top);
                    SetWindowPos(hwnd, nullptr, PillLeft(), PillTop(), 0, 0,
                                 SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    LayoutPillGlass();
                    FileLog(L"snapped to %d,%d", PillLeft(), PillTop());
                }
            }
            // Remember the spot, and the setting it was dragged away from,
            // so an edited setting can take precedence again later.
            Wh_SetIntValue(L"FreeXDrag", g_settings.freeX);
            Wh_SetIntValue(L"FreeYDrag", g_settings.freeY);
            Wh_SetIntValue(L"FreeXBase", Wh_GetIntSetting(L"FreeX"));
            Wh_SetIntValue(L"FreeYBase", Wh_GetIntSetting(L"FreeY"));
            Wh_SetIntValue(L"FreeFromLeftDrag", g_settings.freeFromLeft ? 1 : 0);
            Wh_SetStringValue(L"FreeMonitorDrag", g_settings.freeMonitor.c_str());
            FileLog(L"dragged to %d,%d on %s (%s edge)", g_settings.freeX, g_settings.freeY,
                    g_settings.freeMonitor.c_str(), g_settings.freeFromLeft ? L"left" : L"right");
            PinAboveTaskbar();
        }
        return 0;

    case WM_MOUSEWHEEL: {
        POINT pt = {GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
        ScreenToClient(hwnd, &pt);
        if (SectionAt(pt.x) == FC_AUDIO) AudioHandleWheel(GET_WHEEL_DELTA_WPARAM(wParam));
        else if (SectionAt(pt.x) == FC_MEDIA) MediaHandleWheel(GET_WHEEL_DELTA_WPARAM(wParam));
        return 0;
    }

    case WM_MOUSEMOVE:
        if (AudioVolumeDragActive()) {
            AudioHandleDrag(GET_X_LPARAM(lParam) - AudioSectionX(), GET_Y_LPARAM(lParam));
            return 0;
        }
        if (g_dragArmed) {
            POINT now;
            GetCursorPos(&now);
            int dx = now.x - g_dragStart.x, dy = now.y - g_dragStart.y;
            if (!g_dragging && (dx * dx + dy * dy) < 16) return 0;
            if (!g_dragging) {
                g_dragging = true;
                // A panel mid-reveal would trail behind; drop it for the ride.
                g_reveal = 0.0;
                g_revealTarget = false;
                g_swiping = false;
                KillTimer(hwnd, IDT_REVEAL);
                KillTimer(hwnd, IDT_FADE);
                ApplyReveal();
            }
            SetFreePositionFromRect(g_dragOrigin.x + dx, g_dragOrigin.y + dy);
            SetWindowPos(hwnd, nullptr, PillLeft(), PillTop(), 0, 0,
                         SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            LayoutPillGlass();
            return 0;
        }
        if (!g_tracking) {
            TRACKMOUSEEVENT track = {sizeof(track), TME_LEAVE, hwnd, 0};
            TrackMouseEvent(&track);
            g_tracking = true;
        }
        if (g_hiddenForFullscreen) return 0;
        {
            // The section under the pointer decides the flyout content;
            // sliding along the pill switches it in place.
            FlyoutContent content = SectionAt(GET_X_LPARAM(lParam));
            if (content == FC_MEDIA &&
                !MediaHoverOpensPanel(GET_X_LPARAM(lParam) - MediaSectionX(), GET_Y_LPARAM(lParam))) {
                // Media section outside the album art: no panel; one left
                // open from elsewhere goes away.
                if (g_pointerInPill) {
                    g_pointerInPill = false;
                    ScheduleClose(hwnd);
                }
                return 0;
            }
            if (!g_pointerInPill || content != g_hoverContent) {
                g_pointerInPill = true;
                g_hoverContent = content;
                KillTimer(hwnd, IDT_LINGER);
                OpenSharedFlyout(content);
            }
        }
        return 0;

    case WM_MOUSELEAVE:
        g_tracking = false;
        g_pointerInPill = false;
        MediaHandleLeave();
        ScheduleClose(hwnd);
        return 0;

    case WM_TIMER:
        if (AudioOnTimer(hwnd, wParam) || LockOnTimer(hwnd, wParam) || MediaOnTimer(hwnd, wParam)) return 0;
        if (wParam == IDT_POLL) {
            if (RefreshDevices()) {
                RenderPill();
                if (g_flyout && g_reveal > 0.0) RenderFlyout(255);
            }
            SyncGlowTimer(hwnd);
        } else if (wParam == IDT_GLOW) {
            // One breath every two seconds.
            g_glowPhase += 0.025;
            if (g_glowPhase >= 1.0) g_glowPhase -= 1.0;
            RenderPill();
            if (g_flyout && g_reveal > 0.0) RenderFlyout(255);
        } else if (wParam == IDT_FULLSCREEN) {
            UpdateFullscreenState();
            PinAboveTaskbar();
            // The anchor monitor is not always there - or not yet where it
            // belongs - when the host starts after a boot (the pill used to
            // land on the primary monitor, or at DISPLAY1's pre-arrangement
            // rect, and stay there). The anchored position is re-derived on
            // every tick and the pill follows whenever it differs.
            if (!g_dragging && g_settings.freeMode) {
                static int lastLeft = INT_MIN, lastTop = INT_MIN;
                int left = PillLeft(), top = PillTop();
                if (left != lastLeft || top != lastTop) {
                    if (lastLeft != INT_MIN) {
                        if (top != lastTop || abs(left - lastLeft) > 200)
                            FileLog(L"anchor moved: pill %d,%d -> %d,%d", lastLeft, lastTop, left, top);
                        RelayoutPill();
                    }
                    lastLeft = left;
                    lastTop = top;
                }
            }
        } else if (wParam == IDT_LINGER) {
            KillTimer(hwnd, IDT_LINGER);
            if (!g_pointerInPill && !g_pointerInFlyout) SetRevealTarget(hwnd, false);
        } else if (wParam == IDT_FADE) {
            // 12ms a frame: the swipe crosses in about 200ms.
            g_swipe += 0.06f;
            if (g_swipe >= 1.0f) {
                g_swipe = 1.0f;
                g_swiping = false;
                KillTimer(hwnd, IDT_FADE);
            }
            // The panel may be changing size with the content, so the windows
            // are re-laid every frame, not just repainted.
            if (g_reveal > 0.0) ApplyReveal();
        } else if (wParam == IDT_REVEAL) {
            double target = g_revealTarget ? 1.0 : 0.0;
            // 12ms a frame: opening spans ~190ms, closing ~200ms.
            double step = g_revealTarget ? 0.064 : 0.06;
            if (g_reveal < target) g_reveal = (g_reveal + step > target) ? target : g_reveal + step;
            else if (g_reveal > target) g_reveal = (g_reveal - step < target) ? target : g_reveal - step;
            ApplyReveal();
            if (g_reveal == target) KillTimer(hwnd, IDT_REVEAL);
        }
        return 0;

    case APP_WM_CLOSE:
        MediaShutdown();
        DestroyBlurWindow(g_flyoutGlass);
        DestroyBlurWindow(g_pillGlass);
        if (g_flyout) { DestroyWindow(g_flyout); g_flyout = nullptr; }
        DestroyWindow(hwnd);
        return 0;

    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

static void ApplyWindowLook(HWND hwnd) {
    // We draw the rounded plate ourselves at 16px with antialiasing, so DWM
    // must not clip the window to its own (max ~8px) rounding on top of it.
    DWM_WINDOW_CORNER_PREFERENCE corner = DWMWCP_DONOTROUND;
    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &corner, sizeof(corner));

    if (HMODULE user32 = GetModuleHandleW(L"user32.dll")) {
        auto setComposition =
            (pSetWindowCompositionAttribute)GetProcAddress(user32, "SetWindowCompositionAttribute");
        if (setComposition) {
            // Left disabled: the glass comes from the composition companion
            // window, not from the DWM accent, whose blur is not adjustable.
            ACCENT_POLICY policy = {ACCENT_DISABLED, 0, 0, 0};
            WINDOWCOMPOSITIONATTRIBDATA data = {WCA_ACCENT_POLICY, &policy, sizeof(policy)};
            setComposition(hwnd, &data);
        }
    }
}

static HWND CreateBandedWindow(PCWSTR className, PCWSTR title, int x, int y, int w, int h) {
    HWND hwnd = nullptr;
    if (HMODULE user32 = GetModuleHandleW(L"user32.dll")) {
        auto createInBand = (pCreateWindowInBand)GetProcAddress(user32, "CreateWindowInBand");
        if (createInBand) {
            hwnd = createInBand(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
                                className, title, WS_POPUP, x, y, w, h,
                                nullptr, nullptr, GetModuleHandleW(nullptr), nullptr,
                                ZBID_IMMERSIVE_NOTIFICATION);
        }
    }
    if (!hwnd) {
        hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
                               className, title, WS_POPUP, x, y, w, h,
                               nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    }
    return hwnd;
}

// ================================================================ audio section
//
// The audio section of the island: a square area at the right end of the
// single pill, one ring (the master volume, in the battery's "plenty" green)
// with the output device's icon inside. Pressing or dragging on the ring sets
// the volume by angle and the wheel steps it like the stock volume flyout; the
// section itself never switches devices. Hovering it shows the output devices
// in the shared flyout, where a row switches to that device.

// IPolicyConfig is undocumented but stable since Vista; only SetDefaultEndpoint
// is used, so the preceding slots are declared only to keep the vtable layout.
struct IPolicyConfig : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE GetMixFormat(PCWSTR, WAVEFORMATEX**) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetDeviceFormat(PCWSTR, INT, WAVEFORMATEX**) = 0;
    virtual HRESULT STDMETHODCALLTYPE ResetDeviceFormat(PCWSTR) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetDeviceFormat(PCWSTR, WAVEFORMATEX*, WAVEFORMATEX*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProcessingPeriod(PCWSTR, INT, PINT64, PINT64) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetProcessingPeriod(PCWSTR, PINT64) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetShareMode(PCWSTR, void*) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetShareMode(PCWSTR, void*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetPropertyValue(PCWSTR, const PROPERTYKEY&, PROPVARIANT*) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetPropertyValue(PCWSTR, const PROPERTYKEY&, PROPVARIANT*) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetDefaultEndpoint(PCWSTR deviceId, ERole role) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetEndpointVisibility(PCWSTR, INT) = 0;
};
static const CLSID kCLSID_PolicyConfigClient =
    {0x870af99c, 0x171d, 0x4f9e, {0xaf, 0x0d, 0xe6, 0x3d, 0xf4, 0x0c, 0x2b, 0xc9}};
static const IID kIID_IPolicyConfig =
    {0xf8679f50, 0x850a, 0x41cf, {0x9c, 0x72, 0x43, 0x0f, 0x29, 0x02, 0x90, 0xc8}};

struct AudioDevice {
    std::wstring id;
    std::wstring name;
    bool isDefault = false;
};

enum AudioIconKind { AIK_SPEAKER, AIK_EARBUDS, AIK_HEADSET };

static std::vector<AudioDevice> g_audioDevices;
static std::wstring g_audioDefaultId;
static float g_audioVolume = -1.0f;   // 0..1, <0 unknown
static bool g_audioMuted = false;
static bool g_aVolumeDrag = false;    // pointer went down on the ring

#define IDT_APOLL 6

static const int kAudioMaxRows = 6;
static const REAL kRingThickness = 3.5f;

// ---- geometry: the section is a square, as tall as the pill

static bool AudioIslandActive() { return g_settings.audioIsland; }
static int AudioSectionW() { return AudioIslandActive() ? PillH() : 0; }
static int AudioRows() {
    int n = (int)g_audioDevices.size();
    if (n < 1) n = 1;
    if (n > kAudioMaxRows) n = kAudioMaxRows;
    return n;
}
// Same bottom padding as the battery content, so three devices give exactly
// the battery height and a switch never resizes the window.
static int AudioFlyoutH() { return kFlyoutHeadH + kFlyoutRowH * AudioRows() + kFlyoutBottomPad; }

// ---- keyword lists (";"-separated substrings, case-insensitive)

static bool NameMatchesList(const std::wstring& name, const std::wstring& list) {
    if (list.empty()) return false;
    std::wstring lowerName = name;
    for (auto& c : lowerName) c = (wchar_t)towlower(c);
    size_t start = 0;
    while (start <= list.size()) {
        size_t end = list.find(L';', start);
        if (end == std::wstring::npos) end = list.size();
        std::wstring token = list.substr(start, end - start);
        while (!token.empty() && token.front() == L' ') token.erase(token.begin());
        while (!token.empty() && token.back() == L' ') token.pop_back();
        if (!token.empty()) {
            for (auto& c : token) c = (wchar_t)towlower(c);
            if (lowerName.find(token) != std::wstring::npos) return true;
        }
        start = end + 1;
    }
    return false;
}

static bool AudioExcluded(const std::wstring& name) {
    return NameMatchesList(name, g_settings.audioExclude);
}

// The icon is chosen by name keywords from the settings, not by the endpoint
// form factor: Windows reports every endpoint here as "Speakers".
static AudioIconKind AudioIconFor(const std::wstring& name) {
    if (NameMatchesList(name, g_settings.audioEarbudsKeywords)) return AIK_EARBUDS;
    if (NameMatchesList(name, g_settings.audioHeadsetKeywords)) return AIK_HEADSET;
    return AIK_SPEAKER;
}

// ---- enumeration and control

static IMMDevice* AudioDefaultDevice(IMMDeviceEnumerator* enumerator) {
    IMMDevice* def = nullptr;
    if (FAILED(enumerator->GetDefaultAudioEndpoint(eRender, eMultimedia, &def))) return nullptr;
    return def;
}

static bool RefreshAudio() {
    IMMDeviceEnumerator* enumerator = nullptr;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                __uuidof(IMMDeviceEnumerator), (void**)&enumerator)) ||
        !enumerator) {
        return false;
    }

    std::wstring defaultId;
    float volume = -1.0f;
    bool muted = false;
    if (IMMDevice* def = AudioDefaultDevice(enumerator)) {
        LPWSTR id = nullptr;
        if (SUCCEEDED(def->GetId(&id)) && id) {
            defaultId = id;
            CoTaskMemFree(id);
        }
        IAudioEndpointVolume* vol = nullptr;
        if (SUCCEEDED(def->Activate(__uuidof(IAudioEndpointVolume), CLSCTX_ALL, nullptr,
                                    (void**)&vol)) && vol) {
            float level = 0;
            BOOL mute = FALSE;
            if (SUCCEEDED(vol->GetMasterVolumeLevelScalar(&level))) volume = level;
            if (SUCCEEDED(vol->GetMute(&mute))) muted = mute != FALSE;
            vol->Release();
        }
        def->Release();
    }

    std::vector<AudioDevice> devices;
    IMMDeviceCollection* collection = nullptr;
    if (SUCCEEDED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection)) &&
        collection) {
        UINT count = 0;
        collection->GetCount(&count);
        for (UINT i = 0; i < count; i++) {
            IMMDevice* device = nullptr;
            if (FAILED(collection->Item(i, &device)) || !device) continue;
            AudioDevice entry;
            LPWSTR id = nullptr;
            if (SUCCEEDED(device->GetId(&id)) && id) {
                entry.id = id;
                CoTaskMemFree(id);
            }
            IPropertyStore* props = nullptr;
            if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &props)) && props) {
                PROPVARIANT value;
                PropVariantInit(&value);
                if (SUCCEEDED(props->GetValue(PKEY_Device_FriendlyName, &value)) &&
                    value.vt == VT_LPWSTR && value.pwszVal) {
                    entry.name = value.pwszVal;
                }
                PropVariantClear(&value);
                props->Release();
            }
            device->Release();
            if (entry.id.empty()) continue;
            entry.isDefault = entry.id == defaultId;
            // The default stays listed even when it matches the exclude list,
            // so the section never claims "nothing" while sound is playing.
            if (!entry.isDefault && AudioExcluded(entry.name)) continue;
            devices.push_back(std::move(entry));
        }
        collection->Release();
    }
    enumerator->Release();

    bool changed = defaultId != g_audioDefaultId || muted != g_audioMuted ||
                   fabsf(volume - g_audioVolume) > 0.004f ||
                   devices.size() != g_audioDevices.size();
    if (!changed) {
        for (size_t i = 0; i < devices.size(); i++) {
            if (devices[i].id != g_audioDevices[i].id ||
                devices[i].name != g_audioDevices[i].name) {
                changed = true;
                break;
            }
        }
    }
    g_audioDefaultId = defaultId;
    g_audioVolume = volume;
    g_audioMuted = muted;
    g_audioDevices = std::move(devices);
    return changed;
}

static bool SetDefaultAudio(const std::wstring& id) {
    IPolicyConfig* policy = nullptr;
    if (FAILED(CoCreateInstance(kCLSID_PolicyConfigClient, nullptr, CLSCTX_ALL,
                                kIID_IPolicyConfig, (void**)&policy)) || !policy) {
        FileLog(L"audio: IPolicyConfig unavailable");
        return false;
    }
    HRESULT hr1 = policy->SetDefaultEndpoint(id.c_str(), eConsole);
    HRESULT hr2 = policy->SetDefaultEndpoint(id.c_str(), eMultimedia);
    HRESULT hr3 = S_OK;
    // The communications role is left alone unless asked: headsets expose a
    // separate chat endpoint that Windows routes calls to on purpose.
    if (g_settings.audioSetComms) hr3 = policy->SetDefaultEndpoint(id.c_str(), eCommunications);
    policy->Release();
    FileLog(L"audio: set default -> %s (%08X %08X %08X)", id.c_str(), hr1, hr2, hr3);
    return SUCCEEDED(hr1) && SUCCEEDED(hr2) && SUCCEEDED(hr3);
}

// A short cue on the device that was just picked, so the switch can be heard
// as well as seen. Rendered straight through WASAPI on THAT endpoint (opened
// by id, so there is nothing to wait for), with the engine converting the
// file's format; PlaySound was both slow to start and flipped the cursor to
// the busy shape while it loaded.
static void AudioPlayCueOnDevice(const std::wstring& deviceId, const std::wstring& path) {
    std::thread([deviceId, path] {
        // Read the whole .wav and find its fmt / data chunks.
        HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                                  OPEN_EXISTING, 0, nullptr);
        if (file == INVALID_HANDLE_VALUE) return;
        LARGE_INTEGER size = {};
        GetFileSizeEx(file, &size);
        if (size.QuadPart < 44 || size.QuadPart > 16 * 1024 * 1024) { CloseHandle(file); return; }
        std::vector<BYTE> bytes((size_t)size.QuadPart);
        DWORD read = 0;
        BOOL ok = ReadFile(file, bytes.data(), (DWORD)bytes.size(), &read, nullptr);
        CloseHandle(file);
        if (!ok || read != bytes.size() || memcmp(bytes.data(), "RIFF", 4) || memcmp(bytes.data() + 8, "WAVE", 4)) return;
        const BYTE* fmt = nullptr; DWORD fmtLen = 0;
        const BYTE* data = nullptr; DWORD dataLen = 0;
        size_t pos = 12;
        while (pos + 8 <= bytes.size()) {
            DWORD len = *(const DWORD*)(bytes.data() + pos + 4);
            const BYTE* body = bytes.data() + pos + 8;
            if (pos + 8 + len > bytes.size()) len = (DWORD)(bytes.size() - pos - 8);
            if (!memcmp(bytes.data() + pos, "fmt ", 4)) { fmt = body; fmtLen = len; }
            else if (!memcmp(bytes.data() + pos, "data", 4)) { data = body; dataLen = len; }
            pos += 8 + len + (len & 1);
        }
        if (!fmt || fmtLen < 16 || !data || dataLen == 0) return;
        std::vector<BYTE> fmtBuf(std::max<size_t>(fmtLen, sizeof(WAVEFORMATEXTENSIBLE)), 0);
        memcpy(fmtBuf.data(), fmt, fmtLen);
        WAVEFORMATEX* wf = (WAVEFORMATEX*)fmtBuf.data();
        if (fmtLen < sizeof(WAVEFORMATEX)) wf->cbSize = 0;
        if (wf->nBlockAlign == 0) return;

        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        IMMDeviceEnumerator* enumerator = nullptr;
        IMMDevice* device = nullptr;
        IAudioClient* client = nullptr;
        IAudioRenderClient* render = nullptr;
        do {
            if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                        __uuidof(IMMDeviceEnumerator), (void**)&enumerator))) break;
            if (FAILED(enumerator->GetDevice(deviceId.c_str(), &device))) break;
            if (FAILED(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)&client))) break;
            const DWORD flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            if (FAILED(client->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 10000000, 0, wf, nullptr))) break;
            UINT32 bufferFrames = 0;
            if (FAILED(client->GetBufferSize(&bufferFrames))) break;
            if (FAILED(client->GetService(__uuidof(IAudioRenderClient), (void**)&render))) break;
            UINT32 totalFrames = dataLen / wf->nBlockAlign, written = 0;
            bool started = false;
            while (written < totalFrames) {
                UINT32 padding = 0;
                if (FAILED(client->GetCurrentPadding(&padding))) break;
                UINT32 room = bufferFrames - padding;
                if (room == 0) { Sleep(5); continue; }
                UINT32 chunk = std::min(room, totalFrames - written);
                BYTE* dst = nullptr;
                if (FAILED(render->GetBuffer(chunk, &dst))) break;
                memcpy(dst, data + (size_t)written * wf->nBlockAlign, (size_t)chunk * wf->nBlockAlign);
                render->ReleaseBuffer(chunk, 0);
                written += chunk;
                if (!started) { client->Start(); started = true; }
            }
            if (started) {
                // Let the tail drain before tearing the stream down.
                for (int i = 0; i < 200; i++) {
                    UINT32 padding = 0;
                    if (FAILED(client->GetCurrentPadding(&padding)) || padding == 0) break;
                    Sleep(10);
                }
                client->Stop();
            }
        } while (false);
        if (render) render->Release();
        if (client) client->Release();
        if (device) device->Release();
        if (enumerator) enumerator->Release();
        CoUninitialize();
    }).detach();
}

static void AudioPlaySwitchSound(const std::wstring& deviceId) {
    if (g_settings.audioSwitchSound.empty()) return;
    AudioPlayCueOnDevice(deviceId, g_settings.audioSwitchSound);
}

// Sets the default endpoint's master volume; a set above zero also unmutes,
// which is what turning a physical knob would do.
static void SetAudioVolume(float level) {
    if (level < 0.0f) level = 0.0f;
    if (level > 1.0f) level = 1.0f;
    IMMDeviceEnumerator* enumerator = nullptr;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                __uuidof(IMMDeviceEnumerator), (void**)&enumerator)) ||
        !enumerator) {
        return;
    }
    if (IMMDevice* def = AudioDefaultDevice(enumerator)) {
        IAudioEndpointVolume* vol = nullptr;
        if (SUCCEEDED(def->Activate(__uuidof(IAudioEndpointVolume), CLSCTX_ALL, nullptr,
                                    (void**)&vol)) && vol) {
            vol->SetMasterVolumeLevelScalar(level, nullptr);
            if (level > 0.0f && g_audioMuted) vol->SetMute(FALSE, nullptr);
            vol->Release();
        }
        def->Release();
    }
    enumerator->Release();
    // Reflect immediately; the poll confirms a second later.
    g_audioVolume = level;
    if (level > 0.0f) g_audioMuted = false;
}

// ---- drawing

// Stroked on the same 16-unit grid and pen as the battery icons.
static void DrawAudioIcon(Graphics& g, AudioIconKind kind, REAL cx, REAL cy, REAL size,
                          const Color& color) {
    GraphicsState state = g.Save();
    g.TranslateTransform(cx - size / 2, cy - size / 2);
    g.ScaleTransform(size / 16.0f, size / 16.0f);
    Pen pen(color, 1.2f);
    pen.SetLineJoin(LineJoinRound);
    pen.SetStartCap(LineCapRound);
    pen.SetEndCap(LineCapRound);

    if (kind == AIK_EARBUDS) {
        // The battery pill's bud contour, once per side at 60%, the right one
        // mirrored - so the pair reads as the same object as the L/R donuts.
        for (int side = 0; side < 2; side++) {
            GraphicsState budState = g.Save();
            if (side == 0) {
                g.TranslateTransform(-1.0f, 4.0f);
            } else {
                g.TranslateTransform(17.0f, 4.0f);
                g.ScaleTransform(-1.0f, 1.0f);
            }
            g.ScaleTransform(0.6f, 0.6f);
            Pen budPen(color, 1.2f / 0.6f);
            budPen.SetLineJoin(LineJoinRound);
            GraphicsPath bud;
            bud.AddArc(3.6f, 1.0f, 7.2f, 7.2f, 180.0f, 90.0f);
            bud.AddArc(5.2f, 1.0f, 7.2f, 7.2f, 270.0f, 90.0f);
            bud.AddArc(5.2f, 2.8f, 7.2f, 7.2f, 0.0f, 90.0f);
            bud.AddLine(8.8f, 10.0f, 7.4f, 10.0f);
            bud.AddLine(7.4f, 10.0f, 7.4f, 10.6f);
            bud.AddArc(4.2f, 9.0f, 3.2f, 3.2f, 0.0f, 90.0f);
            bud.AddArc(3.6f, 9.0f, 3.2f, 3.2f, 90.0f, 90.0f);
            bud.CloseFigure();
            g.DrawPath(&budPen, &bud);
            // No driver opening: at this size, two buds with holes read as
            // clutter. The silhouette alone carries the meaning.
            g.Restore(budState);
        }
    } else if (kind == AIK_HEADSET) {
        // Headband arc, two cups, and a boom off the right cup.
        GraphicsPath band;
        band.AddArc(2.0f, 2.0f, 12.0f, 12.0f, 180.0f, 180.0f);
        g.DrawPath(&pen, &band);
        GraphicsPath cupL, cupR;
        RoundedRectPath(cupL, 1.6f, 8.6f, 3.4f, 5.6f, 1.4f);
        RoundedRectPath(cupR, 11.0f, 8.6f, 3.4f, 5.6f, 1.4f);
        g.DrawPath(&pen, &cupL);
        g.DrawPath(&pen, &cupR);
        g.DrawLine(&pen, 11.0f, 13.4f, 8.2f, 14.8f);
    } else {
        // Speaker: box plus cone as one contour, then two sound arcs that are
        // concentric on the cone's mouth and start close to it.
        GraphicsPath body;
        body.AddLine(2.4f, 6.0f, 5.2f, 6.0f);
        body.AddLine(5.2f, 6.0f, 9.0f, 2.8f);
        body.AddLine(9.0f, 2.8f, 9.0f, 13.2f);
        body.AddLine(9.0f, 13.2f, 5.2f, 10.0f);
        body.AddLine(5.2f, 10.0f, 2.4f, 10.0f);
        body.CloseFigure();
        g.DrawPath(&pen, &body);
        g.DrawArc(&pen, 6.6f, 5.6f, 4.8f, 4.8f, -42.0f, 84.0f);
        g.DrawArc(&pen, 4.4f, 3.4f, 9.2f, 9.2f, -42.0f, 84.0f);
    }
    g.Restore(state);
}

static const AudioDevice* AudioDefault() {
    for (const auto& dev : g_audioDevices) if (dev.isDefault) return &dev;
    return nullptr;
}

// Draws the section into the pill at [x, x+w) x [0, h). The plate is the
// pill's; only the ring and icon are drawn here.
static void PaintAudioSection(Graphics& g, int x, int w, int h) {
    REAL cx = x + w / 2.0f, cy = h / 2.0f;
    REAL radius = (kDonutSize - kRingThickness) / 2.0f;

    Pen track(kTrack, kRingThickness);
    g.DrawEllipse(&track, cx - radius, cy - radius, radius * 2, radius * 2);

    const AudioDevice* def = AudioDefault();
    // The ring is the volume, in the battery's "plenty" green so the sections
    // share one palette.
    if (def && !g_audioMuted && g_audioVolume > 0.0f) {
        REAL sweep = 360.0f * (g_audioVolume > 1.0f ? 1.0f : g_audioVolume);
        Pen pen(LevelColor(100), kRingThickness);
        pen.SetStartCap(LineCapRound);
        pen.SetEndCap(LineCapRound);
        g.DrawArc(&pen, cx - radius, cy - radius, radius * 2, radius * 2, -90.0f, sweep);
    }

    DrawAudioIcon(g, def ? AudioIconFor(def->name) : AIK_SPEAKER, cx, cy, kDonutSize * 0.47f,
                  (def && !g_audioMuted) ? kInk : kInkFaint);
}

// Trims to the width with an ellipsis, so a long endpoint name cannot wrap
// into the next row.
static std::wstring FitText(const std::wstring& text, REAL maxW, TextStyle style) {
    if (MeasureUiText(text.c_str(), style) <= maxW) return text;
    std::wstring out = text;
    while (out.size() > 1) {
        out.pop_back();
        std::wstring probe = out + L"\x2026";
        if (MeasureUiText(probe.c_str(), style) <= maxW) return probe;
    }
    return out;
}

// Windows names endpoints "<type>(<adapter>)" - 스피커(2- INZONE Buds - Game). The
// rows split that: the adapter is the primary label, the type word (with the
// icon's own classification taking precedence) goes into the caption beneath,
// where the battery rows carry their level bar. Only a short, space-free prefix
// is treated as the type word; anything else is shown verbatim.
static bool SplitEndpointName(const std::wstring& name, std::wstring& type, std::wstring& adapter) {
    size_t paren = name.find(L'(');
    size_t close = name.rfind(L')');
    if (paren == std::wstring::npos) return false;
    if (close == std::wstring::npos) return false;
    if (close <= paren + 1) return false;
    std::wstring prefix = name.substr(0, paren);
    while (!prefix.empty() && prefix.back() == L' ') prefix.pop_back();
    if (prefix.empty()) return false;
    if (prefix.size() > 12) return false;
    if (prefix.find(L' ') != std::wstring::npos) return false;
    type = prefix;
    adapter = name.substr(paren + 1, close - paren - 1);
    return true;
}

static std::wstring AudioPrimaryName(const AudioDevice& dev) {
    std::wstring type, adapter;
    if (SplitEndpointName(dev.name, type, adapter)) return adapter;
    return dev.name;
}

static std::wstring AudioTypeWord(const AudioDevice& dev) {
    AudioIconKind kind = AudioIconFor(dev.name);
    if (kind == AIK_EARBUDS) return L"이어폰";
    if (kind == AIK_HEADSET) return L"헤드셋";
    std::wstring type, adapter;
    if (SplitEndpointName(dev.name, type, adapter)) return type;
    return L"스피커";
}

static void PaintAudioRows(Graphics& g, int width) {
    const REAL textLeft = (REAL)(kFlyoutPad + 26);
    const REAL checkW = 26.0f;
    if (g_audioDevices.empty()) {
        DrawUiText(L"출력 장치 없음", TS_BODY, TXA_LEFT, textLeft,
                   (REAL)kFlyoutHeadH + 13, (REAL)(width - kFlyoutPad) - textLeft, 24, kInkSoft);
    }
    for (size_t i = 0; i < g_audioDevices.size() && (int)i < kAudioMaxRows; i++) {
        const auto& dev = g_audioDevices[i];
        REAL rowTop = (REAL)(kFlyoutHeadH + (int)i * kFlyoutRowH);

        // Hover: a light plate under the row, inset from the panel edge like a
        // list item. White, not black: the glass sits over dark wallpaper here
        // and an 8% darkening was invisible on it.
        if ((int)i == g_aHoverRow) {
            GraphicsPath hover;
            RoundedRectPath(hover, (REAL)(kFlyoutPad - 8), rowTop + 2,
                            (REAL)(width - kFlyoutPad * 2 + 16), (REAL)(kFlyoutRowH - 4), 8.0f);
            SolidBrush hoverFill(Color(70, 255, 255, 255));
            g.FillPath(&hoverFill, &hover);
        }

        // Same grammar as a battery row: icon and primary label on the first
        // line, and the slot the level bar uses there carries the caption -
        // the device type, plus the default marker.
        DrawAudioIcon(g, AudioIconFor(dev.name), (REAL)(kFlyoutPad + 9), rowTop + 14, 17.0f,
                      dev.isDefault ? kInk : kInkSoft);
        REAL textW = (REAL)(width - kFlyoutPad) - textLeft - checkW;
        TextStyle style = dev.isDefault ? TS_STRONG : TS_BODY;
        std::wstring label = FitText(AudioPrimaryName(dev), textW, style);
        DrawUiText(label.c_str(), style, TXA_LEFT, textLeft, rowTop + 2, textW, 24, kInk);

        std::wstring caption = AudioTypeWord(dev);
        if (dev.isDefault) caption += L" · 기본 출력";
        DrawUiText(caption.c_str(), TS_CAPTION, TXA_LEFT, textLeft, rowTop + 27, textW, 18, kInkSoft);

        if (dev.isDefault) {
            Pen check(kInk, 1.6f);
            check.SetStartCap(LineCapRound);
            check.SetEndCap(LineCapRound);
            check.SetLineJoin(LineJoinRound);
            REAL x = (REAL)(width - kFlyoutPad) - 14.0f, y = rowTop + 9.0f;
            PointF pts[] = {{x, y + 5.5f}, {x + 4.0f, y + 9.5f}, {x + 11.0f, y + 1.5f}};
            g.DrawLines(&check, pts, 3);
        }
    }
}

// ---- shared-flyout callbacks (pointer in the flyout while it shows a list)

static int AudioRowAt(int y) {
    if (g_reveal < 0.999) return -1;
    int rel = y - kFlyoutHeadH;
    if (rel < 0) return -1;
    int row = rel / kFlyoutRowH;
    if (row >= (int)g_audioDevices.size() || row >= kAudioMaxRows) return -1;
    return row;
}

// g_aHoverRow is shared with the lock content (there it is the tile index),
// so one repaint path serves either.
static void AudioFlyoutMouseMove(int y) {
    int row = AudioRowAt(y);
    if (row != g_aHoverRow) {
        g_aHoverRow = row;
        RenderFlyout(255);
    }
}

static void AudioFlyoutLeave() {
    if (g_aHoverRow != -1) {
        g_aHoverRow = -1;
        if (g_reveal > 0.0 && g_flyoutContent != FC_BATTERY) RenderFlyout(255);
    }
}

static void AudioAfterVolumeChange() {
    RenderPill();
    if (g_reveal > 0.0 && g_flyoutContent == FC_AUDIO) RenderFlyout(255);
}

// The switch itself runs off the UI thread: IPolicyConfig takes long enough
// that the pointer over a stalled window turns into the busy cursor. The
// rows flip to the new default at once; the real state is re-read when the
// worker reports back (APP_WM_AUDIO).
static void AudioFlyoutClick(int y) {
    int row = AudioRowAt(y);
    if (row < 0 || g_audioDevices[(size_t)row].isDefault) return;
    std::wstring id = g_audioDevices[(size_t)row].id;
    for (auto& dev : g_audioDevices) dev.isDefault = (dev.id == id);
    g_audioDefaultId = id;
    RenderPill();
    RenderFlyout(255);
    HWND pill = g_pill;
    std::thread([id, pill] {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        if (SetDefaultAudio(id)) AudioPlaySwitchSound(id);
        CoUninitialize();
        if (pill) PostMessageW(pill, APP_WM_AUDIO, 0, 0);
    }).detach();
}

// ---- input, in section-local coordinates

// Volume from a point in the section: the angle around the ring's centre,
// zero at the top and growing clockwise, exactly as the arc is drawn.
static float VolumeAtPoint(int px, int py) {
    double dx = px - AudioSectionW() / 2.0, dy = py - PillH() / 2.0;
    double angle = atan2(dx, -dy);               // 0 at top, +clockwise
    if (angle < 0) angle += 2.0 * 3.14159265358979;
    return (float)(angle / (2.0 * 3.14159265358979));
}

// Only presses on the ring band itself (with a little slack) start a volume
// change; the icon in the middle and the corners fall through to the pill,
// which treats them as a drag handle.
static bool PointOnRing(int px, int py) {
    double dx = px - AudioSectionW() / 2.0, dy = py - PillH() / 2.0;
    double d = sqrt(dx * dx + dy * dy);
    double radius = (kDonutSize - kRingThickness) / 2.0;
    return fabs(d - radius) <= kRingThickness / 2.0 + 5.0;
}

static bool AudioVolumeDragActive() { return g_aVolumeDrag; }

static bool AudioHandleButtonDown(int px, int py) {
    if (!AudioIslandActive() || !PointOnRing(px, py) || !AudioDefault()) return false;
    g_aVolumeDrag = true;
    SetAudioVolume(VolumeAtPoint(px, py));
    AudioAfterVolumeChange();
    return true;
}

static void AudioHandleDrag(int px, int py) {
    // Dragging around the ring keeps setting; leaving the band while held
    // still follows the angle, like a knob.
    SetAudioVolume(VolumeAtPoint(px, py));
    AudioAfterVolumeChange();
}

static void AudioEndVolumeDrag() { g_aVolumeDrag = false; }

static void AudioHandleWheel(int wheelDelta) {
    // Stock volume flyout behaviour: one notch = 2%.
    if (!AudioIslandActive() || !AudioDefault()) return;
    int notches = wheelDelta / WHEEL_DELTA;
    if (notches == 0) notches = wheelDelta > 0 ? 1 : -1;
    float base = g_audioVolume < 0.0f ? 0.0f : g_audioVolume;
    // Snap to the 2% grid first so repeated notches land on round values.
    float level = (float)((int)(base * 50.0f + (notches > 0 ? 0.0001f : 0.9999f)) + notches) / 50.0f;
    SetAudioVolume(level);
    AudioAfterVolumeChange();
}

static void AudioInit(HWND pill) {
    if (!AudioIslandActive()) return;
    RefreshAudio();
    SetTimer(pill, IDT_APOLL, 1000, nullptr);
    FileLog(L"audio section devices=%d", (int)g_audioDevices.size());
}

static bool AudioOnTimer(HWND, WPARAM id) {
    if (id != IDT_APOLL) return false;
    if (!g_aVolumeDrag && RefreshAudio()) AudioAfterVolumeChange();
    return true;
}

// ================================================================ media section
//
// A port of Salyts' "Taskbar Fluent Media Player" (v1.6.0) into the island: the
// same layout the user runs it with on the taskbar - album art 32px (radius
// 10), a two-line text stack (artist 10pt above, bouncing title 13pt below,
// max 180px), the prev / play-pause / next buttons (28px, radius 8, 12px
// Segoe Fluent filled glyphs), and the 10-bar stereo visualizer (2px bars,
// 2px gaps, 5px idle) at the right - drawn with the island's own GDI+ /
// DirectWrite stack instead of XAML. Media data comes from the same source:
// GlobalSystemMediaTransportControlsSessionManager, with the original's
// session picking (auto-switch to whatever is playing, user switch sticks),
// browser-art suppression and control set. The visualizer is the original's
// WASAPI loopback + 1024-point FFT + 7 log bands, verbatim.
//
// Input, as configured in the original: buttons do their thing; the mouse
// wheel anywhere on the section switches tracks (up = previous); right click
// opens the original's context menu (Repeat > / Shuffle toggle / Forward 5s /
// Rewind 5s / Next / Previous / Switch Sessions / Open media app); a left
// click on the player itself does nothing, and the album art is not a button.
// Hovering shows the shared flyout with the media sessions; a row switches.

#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.Control.h>
#include <winrt/Windows.Storage.Streams.h>
#include <wincodec.h>
#include <shlwapi.h>
#include <audioclient.h>
#include <shellapi.h>
#include <propsys.h>

#include <algorithm>
#include <atomic>
#include <mutex>
#include <optional>

using namespace winrt::Windows::Media::Control;
using winrt::Windows::Storage::Streams::DataReader;

#define IDT_MSCROLL 10
#define IDT_MVIZ    11
#define IDT_MTIME   12
#define IDT_MWIDTH  13
#define APP_WM_MEDIA (WM_APP + 2)

// ---- the layout the user runs the original with (its settings, verbatim)

static const int kMArt = 32;                 // albumArtWidth/Height 32
static const REAL kMArtRadius = 10.0f;       // albumArtCornerRadius 10
static const int kMPanelMargin = 4;          // panel Margin {4,2,4,2}
static const int kMTextMargin = 5;           // textAreaMargin 5 5
static const int kMTextSpacing = 2;          // textSpacing 2
static const REAL kMTitleSize = 13.0f;       // titleFontSize 13
static const REAL kMArtistSize = 10.0f;      // artistFontSize 10
static const int kMBtn = 28;                 // buttonSize 28
static const REAL kMBtnRadius = 8.0f;        // buttonCornerRadius 8
static const REAL kMIconSize = 12.0f;        // buttonIconSize 12
static const int kMBtnMargin = 2;            // mediaButtonsMargin 2 2
static const int kMBtnCount = 3;             // prev, play, next
static const int kMVizGap = 6;               // kVizSectionGap
static const int kMVizBars = 10;             // vizBarCountGap 10 2
static const int kMVizBarGap = 2;
static const int kMVizBarW = 2;              // vizBarSize 2 5
static const int kMVizIdle = 5;
static const int kMVizZone = 32;             // VizZoneHeight = max(art, button)
static const int kMScrollStep = 1;           // scrollSpeed 1 px / 16ms
static const int kMScrollPause = 1000;       // scrollPauseDuration
static const int kMPauseOverlayIcon = 16;    // pauseOverlayIconSize
static const int kMPauseOverlayAlpha = 153;  // pauseOverlayOpacity 60%
static const wchar_t* const kMNoMediaTitle = L"재생 대기 중...";
static const wchar_t* const kMEmptyTitle = L"제목 없는 미디어";
static const wchar_t* const kMEmptyArtist = L"이름 없는 아티스트";
static const wchar_t* const kMNoMediaArtist = L"이름 없는 아티스트";

// Segoe Fluent Icons, "fluent_filled" style, as the original's GetGlyphWithStyle.
static const wchar_t* const kMGlyphPrev = L"\uF8AC";
static const wchar_t* const kMGlyphPause = L"\uF8AE";   // shown while playing
static const wchar_t* const kMGlyphPlay = L"\uF5B0";
static const wchar_t* const kMGlyphNext = L"\uF8AD";
static const wchar_t* const kMGlyphPauseOverlay = L"\uE769";
static const wchar_t* const kMGlyphEmptyArt = L"\uE189";
static const wchar_t* const kMGlyphRewind = L"\uE627";
static const wchar_t* const kMGlyphForward = L"\uE628";
static const wchar_t* const kMGlyphShuffle = L"\uE8B1";
static const wchar_t* const kMGlyphRepeatOff = L"\uF5E7";
static const wchar_t* const kMGlyphRepeatAll = L"\uE8EE";
static const wchar_t* const kMGlyphRepeatOne = L"\uE8ED";
static const wchar_t* const kMGlyphSessions = L"";   // "Switch" - the original used E974, a bare chevron
static const wchar_t* const kMGlyphOpenApp = L"\uE8A7";

// ---- media state (the original's MediaState, minus the app icon)

enum class MRepeat { Off = 0, All = 1, One = 2 };

struct MediaState {
    std::wstring title, artist, aumid;
    bool isPlaying = false;
    bool hasMedia = false;
    std::vector<BYTE> thumb;
    uint64_t thumbHash = 0, thumbSize = 0;
    bool canPrev = true, canNext = true, canShuffle = true, canRepeat = true, canSeek = true;
    int64_t posMs = 0, endMs = 0, updatedMs = 0;   // timeline, as last reported
};
struct MediaSessionInfo {
    std::wstring aumid, title, artist;
    bool playing = false, current = false;
};

static MediaState g_media;
static std::mutex g_mediaMtx;
static std::vector<MediaSessionInfo> g_mSessions;   // for the flyout, under g_mediaMtx
static std::atomic<bool> g_mShuffle{false};
static std::atomic<MRepeat> g_mRepeat{MRepeat::Off};
static std::atomic<int> g_mSessionCount{0};
static std::atomic<bool> g_mHasSession{false};
static std::atomic<bool> g_mUnloading{false};

static std::mutex g_mSessionMtx;
[[clang::no_destroy]] static GlobalSystemMediaTransportControlsSessionManager g_mMgr{nullptr};
[[clang::no_destroy]] static GlobalSystemMediaTransportControlsSession g_mCur{nullptr};
static bool g_mUserSwitched = false;
static std::atomic<bool> g_mForceRefresh{false};
static winrt::event_token g_mEvSessions{}, g_mEvCurrent{}, g_mEvProps{}, g_mEvPlayback{}, g_mEvTimeline{};
static HANDLE g_mThread = nullptr, g_mStop = nullptr;

// browser-art suppression state (original: g_lastTitleArtistKey & friends)
static std::wstring g_mLastKey;
static uint64_t g_mSuspectSize = 0, g_mSuspectHash = 0;
static bool g_mArtDelay = false, g_mArtNewBrowser = false;

// UI-thread copies
static std::wstring g_mTitle, g_mArtist;      // as displayed (placeholders applied)
static bool g_mPlaying = false, g_mHasMedia = false;
static bool g_mCanPrev = true, g_mCanNext = true;
static uint64_t g_mShownThumbHash = ~0ull;
static std::vector<BYTE> g_mArtPixels;        // backing store of g_mArt
static Bitmap* g_mArt = nullptr;
static int g_mHoverBtn = -1, g_mPressBtn = -1;
static bool g_mPointerIn = false;

// ---- settings-driven geometry

static bool MediaIslandActive() { return g_settings.mediaIsland; }

static REAL MediaTitleW();
static REAL MediaArtistW();
static int MediaTextMaxW() { return g_settings.mediaTextMaxW > 0 ? g_settings.mediaTextMaxW : 180; }
// The pill's spectrum is an icon-sized glyph beside the artist name: 10 bars,
// 1px wide, 1px apart, 10px tall at most.
// A 13x13 square: 7 bars resampled from the 10 bands, 1 px wide, 1 px
// apart, up to 13 px tall (the artist line is 14 px).
static const int kMMiniBars = 7, kMMiniBar = 1, kMMiniGap = 1, kMMiniH = 8, kMMiniPad = 5;

static IDWriteTextFormat* MediaTextFormat(REAL size);

// Offset of the artist text's baseline inside its box (the box is vertically
// centred by DirectWrite), so the bars can stand on the same line as the
// letters.
static REAL MediaArtistBaseline(REAL boxH) {
    static REAL cached = -1.0f;
    if (cached >= 0.0f) return cached;
    IDWriteTextFormat* format = MediaTextFormat(10.0f);
    if (!g_dwrite || !format) return boxH / 2.0f + 4.0f;
    IDWriteTextLayout* layout = nullptr;
    if (FAILED(g_dwrite->CreateTextLayout(L"Ag", 2, format, 200.0f, boxH, &layout))) return boxH / 2.0f + 4.0f;
    DWRITE_LINE_METRICS line = {};
    UINT32 count = 0;
    layout->GetLineMetrics(&line, 1, &count);
    layout->Release();
    cached = (boxH - line.height) / 2.0f + line.baseline;
    return cached;
}
static int MediaMiniVizW() {
    return g_settings.mediaViz ? kMMiniBars * kMMiniBar + (kMMiniBars - 1) * kMMiniGap : 0;
}
static int MediaTextTargetW() {
    float artistLine = MediaArtistW() + (g_settings.mediaViz ? kMMiniPad + MediaMiniVizW() : 0);
    int w = (int)ceilf(std::max(MediaTitleW(), artistLine));
    return std::min(std::max(w, 0), MediaTextMaxW());
}
// The shown text width eases toward the target (IDT_MWIDTH), so the pill
// grows and shrinks with a new track instead of jumping.
static float g_mTextWShown = -1.0f;
static int MediaTextW() {
    return g_mTextWShown < 0.0f ? MediaTextTargetW() : (int)(g_mTextWShown + 0.5f);
}
static int MediaVizW() { return 0; }   // the spectrum now sits inside the text column
static int MediaButtonsW() { return 0; }   // the transport lives in the panel now
// pad [art] [5 text 5] [2 buttons 2] [6 viz] pad
static int MediaSectionW() {
    if (!MediaIslandActive()) return 0;
    return kMPanelMargin + kMArt + kMTextMargin * 2 + MediaTextW() + MediaButtonsW() +
           MediaVizW() + kMPanelMargin;
}
static int MediaArtX() { return kMPanelMargin; }
static int MediaTextX() { return MediaArtX() + kMArt + kMTextMargin; }
static int MediaButtonsX() { return MediaTextX() + MediaTextW() + kMTextMargin + kMBtnMargin; }
static int MediaVizX() { return MediaTextX() + MediaTextW() + kMTextMargin + kMVizGap; }

// ---- DirectWrite formats for the original's type: Segoe UI Variable Display

static IDWriteTextFormat* MediaTextFormat(REAL size) {
    static IDWriteTextFormat* cache[2] = {};
    int slot = size > 11.0f ? 0 : 1;
    if (cache[slot]) return cache[slot];
    if (!g_dwrite) return nullptr;
    IDWriteTextFormat* format = nullptr;
    if (FAILED(g_dwrite->CreateTextFormat(L"Segoe UI Variable Display", nullptr,
                                          DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL,
                                          DWRITE_FONT_STRETCH_NORMAL, size, L"ko-kr", &format))) {
        if (FAILED(g_dwrite->CreateTextFormat(L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_NORMAL,
                                              DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                                              size, L"ko-kr", &format)))
            return nullptr;
    }
    format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
    format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    cache[slot] = format;
    return format;
}

static IDWriteTextFormat* MediaIconFormat(REAL size) {
    static IDWriteTextFormat* cache[3] = {};
    int slot = size > 14.0f ? 1 : size < 11.5f ? 2 : 0;
    if (cache[slot]) return cache[slot];
    if (!g_dwrite) return nullptr;
    IDWriteTextFormat* format = nullptr;
    if (FAILED(g_dwrite->CreateTextFormat(L"Segoe Fluent Icons", nullptr, DWRITE_FONT_WEIGHT_NORMAL,
                                          DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                                          size, L"en-us", &format))) {
        if (FAILED(g_dwrite->CreateTextFormat(L"Segoe MDL2 Assets", nullptr, DWRITE_FONT_WEIGHT_NORMAL,
                                              DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                                              size, L"en-us", &format)))
            return nullptr;
    }
    format->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER);
    format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
    cache[slot] = format;
    return format;
}

static REAL MediaMeasure(const std::wstring& text, REAL size) {
    if (!g_dwrite || text.empty()) return 0.0f;
    IDWriteTextFormat* format = MediaTextFormat(size);
    if (!format) return 0.0f;
    IDWriteTextLayout* layout = nullptr;
    if (FAILED(g_dwrite->CreateTextLayout(text.c_str(), (UINT32)text.size(), format, 4096.0f,
                                          64.0f, &layout)))
        return 0.0f;
    DWRITE_TEXT_METRICS m = {};
    layout->GetMetrics(&m);
    layout->Release();
    return m.width;
}

static REAL g_mTitleW = 0.0f, g_mArtistW = 0.0f;
static REAL MediaTitleW() { return g_mTitleW; }
static REAL MediaArtistW() { return g_mArtistW; }

// Text through the shared D2D target, at a given format, clipped to a rect.
static void MediaDrawText(const std::wstring& text, IDWriteTextFormat* format, REAL x, REAL y,
                          REAL w, REAL h, const Color& color) {
    if (!g_textRt || !format || text.empty()) return;
    ID2D1SolidColorBrush* brush = nullptr;
    D2D1_COLOR_F rgba = {color.GetR() / 255.0f, color.GetG() / 255.0f, color.GetB() / 255.0f,
                         color.GetA() / 255.0f * g_textAlpha};
    if (FAILED(g_textRt->CreateSolidColorBrush(rgba, &brush))) return;
    D2D1_RECT_F box = {x, y, x + w, y + h};
    g_textRt->DrawText(text.c_str(), (UINT32)text.size(), format, box, brush,
                       (D2D1_DRAW_TEXT_OPTIONS)(D2D1_DRAW_TEXT_OPTIONS_CLIP | 0x4 /* ENABLE_COLOR_FONT */));
    brush->Release();
}

static void MediaDrawGlyph(const wchar_t* glyph, REAL size, REAL cx, REAL cy, const Color& color) {
    IDWriteTextFormat* format = MediaIconFormat(size);
    REAL box = size * 2.0f;
    MediaDrawText(glyph, format, cx - box / 2, cy - box / 2, box, box, color);
}

// ---- title scrolling (the original's TickScrollState, bounce mode)

struct MScroll {
    double offset = 0.0, textWidth = 0.0, viewWidth = 0.0;
    bool forward = true, active = false, pausing = true;
    int pauseTick = kMScrollPause;
};
static MScroll g_mScroll;

static void MediaResetScroll() {
    g_mScroll = MScroll{};
}

static void MediaTickScroll(MScroll& s) {
    if (!s.active) return;
    if (s.pausing) {
        s.pauseTick -= 16;
        if (s.pauseTick <= 0) { s.pausing = false; s.pauseTick = 0; }
        return;
    }
    double maxOff = s.textWidth - s.viewWidth + 10.0;
    if (maxOff < 0.0) maxOff = 0.0;
    if (s.forward) {
        s.offset += kMScrollStep;
        if (s.offset >= maxOff) { s.offset = maxOff; s.forward = false; s.pausing = true; s.pauseTick = kMScrollPause; }
    } else {
        s.offset -= kMScrollStep;
        if (s.offset <= 0.0) { s.offset = 0.0; s.forward = true; s.pausing = true; s.pauseTick = kMScrollPause; }
    }
}

// ---- visualizer: WASAPI loopback + FFT, analysed the way the user's Lano
// Visualizer (Rainmeter AudioLevel) is configured: FFT 1024 / hop 512, Hann,
// attack 100ms / decay 60ms per bin, 12 log bands 20..16500 Hz, dB mapping
// with a 60 dB sensitivity, a 3-band neighbour blend with Lano's per-bar
// divisors (bass held back, treble tapered), and a 2-frame rolling average.
// Level is volume-independent: when the endpoint applies its volume in
// software (loopback is post-volume there) the samples are divided by the
// current master gain; when the device does it in hardware the loopback is
// already pre-volume and is left alone. A default-device change or a device
// loss re-binds the capture (and re-queries that flag).

static constexpr int VIZ_FFT_SIZE = 1024;
static constexpr int VIZ_HOP = VIZ_FFT_SIZE / 2;
static constexpr int VIZ_NUM_BANDS = kMVizBars + 2;      // Lano: BarCount + 2
static constexpr float VIZ_PI = 3.14159265f;
static constexpr float VIZ_FREQ_MIN = 20.0f, VIZ_FREQ_MAX = 16500.0f;
static constexpr float VIZ_SENS_DB = 60.0f;
static constexpr float VIZ_ATTACK_MS = 100.0f, VIZ_DECAY_MS = 60.0f;
// Lano's MeasureBandsSmoothed divisors, sampled across its 89 bars for ours.
static constexpr float VIZ_DIV[kMVizBars] = {6.f, 4.f, 3.f, 2.2f, 2.2f, 2.2f, 2.2f, 2.5f, 3.5f, 5.f};

static std::atomic<float> g_VizBars[kMVizBars] = {};     // analysed, 0..1
static std::atomic<bool> g_CaptureRunning{false};
[[clang::no_destroy]] static std::optional<std::thread> g_CaptureThread;
static HANDLE g_hCaptureEvent = nullptr;
static std::atomic<bool> g_VizDeviceChanged{false};
static std::mutex g_captureThreadMtx;

class VizEndpointNotificationClient : public IMMNotificationClient {
public:
    virtual ~VizEndpointNotificationClient() = default;
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&m_ref); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG ref = InterlockedDecrement(&m_ref);
        if (ref == 0) delete this;
        return ref;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IMMNotificationClient)) {
            *ppv = static_cast<IMMNotificationClient*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    HRESULT STDMETHODCALLTYPE OnDefaultDeviceChanged(EDataFlow flow, ERole, LPCWSTR) override {
        if (flow == eRender) g_VizDeviceChanged.store(true);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE OnDeviceAdded(LPCWSTR) override { g_VizDeviceChanged.store(true); return S_OK; }
    HRESULT STDMETHODCALLTYPE OnDeviceRemoved(LPCWSTR) override { g_VizDeviceChanged.store(true); return S_OK; }
    HRESULT STDMETHODCALLTYPE OnDeviceStateChanged(LPCWSTR, DWORD) override { g_VizDeviceChanged.store(true); return S_OK; }
    HRESULT STDMETHODCALLTYPE OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) override { return S_OK; }
private:
    LONG m_ref = 1;
};

static float g_HannWindow[VIZ_FFT_SIZE] = {};
static float g_TwiddleRe[VIZ_FFT_SIZE / 2] = {};
static float g_TwiddleIm[VIZ_FFT_SIZE / 2] = {};

static void BuildHannWindow() {
    for (int i = 0; i < VIZ_FFT_SIZE; i++)
        g_HannWindow[i] = 0.5f * (1.f - cosf(2.f * VIZ_PI * i / (VIZ_FFT_SIZE - 1)));
}
static void BuildTwiddleFactors() {
    for (int i = 0; i < VIZ_FFT_SIZE / 2; i++) {
        float ang = -2.0f * VIZ_PI * i / VIZ_FFT_SIZE;
        g_TwiddleRe[i] = cosf(ang);
        g_TwiddleIm[i] = sinf(ang);
    }
}
static void VizFFT(std::vector<float>& re, std::vector<float>& im) {
    int n = (int)re.size();
    for (int i = 1, j = 0; i < n; i++) {
        int bit = n >> 1;
        for (; j & bit; bit >>= 1) j ^= bit;
        j ^= bit;
        if (i < j) { std::swap(re[i], re[j]); std::swap(im[i], im[j]); }
    }
    for (int len = 2; len <= n; len <<= 1) {
        int halfLen = len / 2;
        int stride = n / len;
        for (int i = 0; i < n; i += len) {
            for (int j = 0; j < halfLen; j++) {
                float wRe = g_TwiddleRe[j * stride], wIm = g_TwiddleIm[j * stride];
                float uRe = re[i + j], uIm = im[i + j];
                float vRe = re[i + j + halfLen] * wRe - im[i + j + halfLen] * wIm;
                float vIm = re[i + j + halfLen] * wIm + im[i + j + halfLen] * wRe;
                re[i + j] = uRe + vRe;  im[i + j] = uIm + vIm;
                re[i + j + halfLen] = uRe - vRe;  im[i + j + halfLen] = uIm - vIm;
            }
        }
    }
}

struct VizClient {
    IAudioClient* client = nullptr;
    IAudioCaptureClient* capture = nullptr;
    IAudioEndpointVolume* volume = nullptr;
    UINT32 sampleRate = 48000, channels = 2;
    bool isFloat = true;
    bool hardwareVolume = false;
    void Release() {
        if (capture) { capture->Release(); capture = nullptr; }
        if (client) { client->Stop(); client->Release(); client = nullptr; }
        if (volume) { volume->Release(); volume = nullptr; }
    }
};

static bool VizInitAudioClient(IMMDeviceEnumerator* pEnum, VizClient& vc, HANDLE hEvent) {
    vc.Release();
    IMMDevice* pDev = nullptr;
    if (FAILED(pEnum->GetDefaultAudioEndpoint(eRender, eConsole, &pDev))) return false;
    IAudioClient* pC = nullptr;
    HRESULT hr = pDev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)&pC);
    if (SUCCEEDED(hr)) {
        IAudioEndpointVolume* vol = nullptr;
        if (SUCCEEDED(pDev->Activate(__uuidof(IAudioEndpointVolume), CLSCTX_ALL, nullptr, (void**)&vol)) && vol) {
            DWORD mask = 0;
            if (SUCCEEDED(vol->QueryHardwareSupport(&mask)))
                vc.hardwareVolume = (mask & ENDPOINT_HARDWARE_SUPPORT_VOLUME) != 0;
            vc.volume = vol;
        }
    }
    pDev->Release();
    if (FAILED(hr)) return false;
    WAVEFORMATEX* pwfx = nullptr;
    pC->GetMixFormat(&pwfx);
    if (!pwfx) { pC->Release(); return false; }
    vc.sampleRate = pwfx->nSamplesPerSec;
    vc.channels = pwfx->nChannels;
    vc.isFloat = (pwfx->wFormatTag == WAVE_FORMAT_IEEE_FLOAT) ||
                 (pwfx->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
                  reinterpret_cast<WAVEFORMATEXTENSIBLE*>(pwfx)->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
    hr = pC->Initialize(AUDCLNT_SHAREMODE_SHARED,
                        AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 200000, 0,
                        pwfx, nullptr);
    CoTaskMemFree(pwfx);
    if (FAILED(hr)) { pC->Release(); return false; }
    if (hEvent) pC->SetEventHandle(hEvent);
    IAudioCaptureClient* pCap = nullptr;
    if (FAILED(pC->GetService(__uuidof(IAudioCaptureClient), (void**)&pCap))) { pC->Release(); return false; }
    if (FAILED(pC->Start())) { pCap->Release(); pC->Release(); return false; }
    vc.client = pC;
    vc.capture = pCap;
    FileLog(L"viz: bound %u Hz %u ch %s volume", vc.sampleRate, vc.channels,
            vc.hardwareVolume ? L"hardware" : L"software");
    return true;
}

// Linear gain the endpoint currently applies (1.0 when it is done in hardware,
// where the loopback is pre-volume anyway). Muted software volume is silence
// either way; nothing to recover there.
static float VizVolumeGain(VizClient& vc) {
    if (vc.hardwareVolume || !vc.volume) return 1.0f;
    float dB = 0.0f;
    if (FAILED(vc.volume->GetMasterVolumeLevel(&dB))) return 1.0f;
    float gain = powf(10.0f, dB / 20.0f);
    if (gain < 0.01f) gain = 0.01f;      // at most +40 dB of make-up
    if (gain > 1.0f) gain = 1.0f;
    return gain;
}

static void VizCaptureThreadProc() {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    BuildHannWindow();
    BuildTwiddleFactors();
    IMMDeviceEnumerator* pEnum = nullptr;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                __uuidof(IMMDeviceEnumerator), (void**)&pEnum))) {
        g_CaptureRunning.store(false);
        CoUninitialize();
        return;
    }
    auto* notifyClient = new VizEndpointNotificationClient();
    bool notifyRegistered = SUCCEEDED(pEnum->RegisterEndpointNotificationCallback(notifyClient));
    VizClient vc;
    g_VizDeviceChanged.store(false);
    VizInitAudioClient(pEnum, vc, g_hCaptureEvent);

    static constexpr int RING_CAP = VIZ_FFT_SIZE * 4;
    std::vector<float> ringBuf(RING_CAP, 0.f);
    int ringHead = 0, ringCount = 0;
    std::vector<float> re(VIZ_FFT_SIZE), im(VIZ_FFT_SIZE);
    std::vector<float> smooth(VIZ_FFT_SIZE / 2 + 1, 0.f);   // per-bin attack/decay state
    float bands[VIZ_NUM_BANDS] = {};
    float prevBar[kMVizBars] = {};
    float gain = 1.0f;
    ULONGLONG lastReinitAttempt = GetTickCount64() - 1000, lastGainPoll = 0;

    while (g_CaptureRunning.load(std::memory_order_relaxed)) {
        if (g_hCaptureEvent) WaitForSingleObject(g_hCaptureEvent, 20);
        else Sleep(8);
        bool needsReinit = g_VizDeviceChanged.exchange(false) || !vc.client;
        if (needsReinit) {
            ULONGLONG now = GetTickCount64();
            if (now - lastReinitAttempt >= 500) {
                lastReinitAttempt = now;
                ringHead = 0; ringCount = 0;
                std::fill(smooth.begin(), smooth.end(), 0.f);
                VizInitAudioClient(pEnum, vc, g_hCaptureEvent);
            }
        }
        if (!vc.capture) {
            for (int b = 0; b < kMVizBars; b++) g_VizBars[b].store(0.f);
            continue;
        }
        ULONGLONG now = GetTickCount64();
        if (now - lastGainPoll >= 250) { lastGainPoll = now; gain = VizVolumeGain(vc); }
        const float comp = 1.0f / gain;

        UINT32 packetSize = 0;
        HRESULT hr = vc.capture->GetNextPacketSize(&packetSize);
        if (hr == AUDCLNT_E_DEVICE_INVALIDATED) { g_VizDeviceChanged.store(true); continue; }
        bool gotAudio = false;
        while (SUCCEEDED(hr) && packetSize > 0) {
            BYTE* pData = nullptr;
            UINT32 numFrames = 0;
            DWORD flags = 0;
            HRESULT hrBuf = vc.capture->GetBuffer(&pData, &numFrames, &flags, nullptr, nullptr);
            if (hrBuf == AUDCLNT_E_DEVICE_INVALIDATED) { g_VizDeviceChanged.store(true); break; }
            if (FAILED(hrBuf)) break;
            bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) || !pData;
            for (UINT32 f = 0; f < numFrames; f++) {
                float mono = 0.f;
                if (!silent) {
                    if (vc.isFloat) {
                        const float* src = reinterpret_cast<const float*>(pData) + f * vc.channels;
                        for (UINT32 c = 0; c < vc.channels; c++) mono += src[c];
                    } else {
                        const INT16* src = reinterpret_cast<const INT16*>(pData) + f * vc.channels;
                        for (UINT32 c = 0; c < vc.channels; c++) mono += src[c] / 32768.f;
                    }
                    mono = mono / (float)vc.channels * comp;
                }
                ringBuf[ringHead] = mono;
                ringHead = (ringHead + 1) % RING_CAP;
                if (ringCount < RING_CAP) ringCount++;
            }
            gotAudio = true;
            vc.capture->ReleaseBuffer(numFrames);
            hr = vc.capture->GetNextPacketSize(&packetSize);
            if (hr == AUDCLNT_E_DEVICE_INVALIDATED) { g_VizDeviceChanged.store(true); break; }
        }
        (void)gotAudio;

        while (ringCount >= VIZ_FFT_SIZE) {
            int readStart = (ringHead - ringCount + RING_CAP) % RING_CAP;
            for (int i = 0; i < VIZ_FFT_SIZE; i++) {
                re[i] = ringBuf[(readStart + i) % RING_CAP] * g_HannWindow[i];
                im[i] = 0.f;
            }
            ringCount -= VIZ_HOP;
            VizFFT(re, im);

            // Power per bin, full-scale sine -> about 1.0 (Hann halves the
            // peak, so the 2/N amplitude scale becomes 4/N).
            const float hopMs = 1000.0f * VIZ_HOP / (float)vc.sampleRate;
            const float kAtt = expf(logf(0.01f) * hopMs / VIZ_ATTACK_MS);
            const float kDec = expf(logf(0.01f) * hopMs / VIZ_DECAY_MS);
            const float ampScale = 4.0f / (float)VIZ_FFT_SIZE;
            for (int k = 0; k <= VIZ_FFT_SIZE / 2; k++) {
                float p = (re[k] * re[k] + im[k] * im[k]) * ampScale * ampScale;
                float y = smooth[k];
                float kf = (p > y) ? kAtt : kDec;
                smooth[k] = p + kf * (y - p);
            }

            // Log-spaced bands: mean power of the bins each covers.
            const float df = (float)vc.sampleRate / VIZ_FFT_SIZE;
            for (int b = 0; b < VIZ_NUM_BANDS; b++) {
                float f0 = VIZ_FREQ_MIN * powf(VIZ_FREQ_MAX / VIZ_FREQ_MIN, (float)b / VIZ_NUM_BANDS);
                float f1 = VIZ_FREQ_MIN * powf(VIZ_FREQ_MAX / VIZ_FREQ_MIN, (float)(b + 1) / VIZ_NUM_BANDS);
                int k0 = std::max(1, (int)(f0 / df)), k1 = std::max(k0 + 1, (int)(f1 / df));
                k1 = std::min(k1, VIZ_FFT_SIZE / 2);
                float sum = 0.f;
                for (int k = k0; k < k1; k++) sum += smooth[k];
                float mean = sum / (float)(k1 - k0);
                // AudioLevel: 10 * log10(x) / sensitivity + 1, clamped at 0.
                float v = mean > 1e-12f
                    ? (10.0f * log10f(mean) + (float)g_settings.mediaVizGainDb) / VIZ_SENS_DB + 1.0f
                    : 0.f;
                bands[b] = std::max(0.f, std::min(1.f, v));
            }

            // Lano's neighbour blend and 2-frame average.
            for (int i = 0; i < kMVizBars; i++) {
                float bar = (bands[i] + bands[i + 1] + bands[i + 2]) / VIZ_DIV[i];
                bar = std::max(0.f, std::min(1.f, bar));
                float shown = (bar + prevBar[i]) * 0.5f;
                prevBar[i] = bar;
                g_VizBars[i].store(shown, std::memory_order_relaxed);
            }
        }
    }
    vc.Release();
    if (notifyRegistered) pEnum->UnregisterEndpointNotificationCallback(notifyClient);
    notifyClient->Release();
    pEnum->Release();
    CoUninitialize();
}

static void StartVizCaptureThread() {
    std::lock_guard<std::mutex> lk(g_captureThreadMtx);
    if (g_CaptureRunning.load()) return;
    if (g_CaptureThread && g_CaptureThread->joinable()) g_CaptureThread->join();
    g_CaptureThread.reset();
    if (!g_hCaptureEvent) g_hCaptureEvent = CreateEvent(nullptr, FALSE, FALSE, nullptr);
    g_CaptureRunning.store(true);
    g_CaptureThread.emplace(VizCaptureThreadProc);
}
static void StopVizCaptureThread() {
    g_CaptureRunning.store(false);
    if (g_hCaptureEvent) SetEvent(g_hCaptureEvent);
    std::lock_guard<std::mutex> lk(g_captureThreadMtx);
    if (g_CaptureThread) {
        if (g_CaptureThread->joinable()) g_CaptureThread->join();
        g_CaptureThread.reset();
    }
    if (g_hCaptureEvent) { CloseHandle(g_hCaptureEvent); g_hCaptureEvent = nullptr; }
    for (int i = 0; i < kMVizBars; i++) g_VizBars[i].store(0.f);
}

// The displayed bar heights: the analysis already carries the attack/decay,
// so the UI only follows it closely (a touch of easing hides the 16ms grid).
static float g_VizPeak[kMVizBars] = {};
static float g_VizTarget[kMVizBars] = {};

static bool VizStep() {
    bool moving = false;
    for (int i = 0; i < kMVizBars; i++) {
        g_VizTarget[i] = g_VizBars[i].load(std::memory_order_relaxed);
        float cur = g_VizPeak[i];
        float next = cur + (g_VizTarget[i] - cur) * 0.6f;
        if (fabsf(next - g_VizTarget[i]) < 0.002f) next = g_VizTarget[i];
        if (fabsf(next - cur) > 0.0005f) moving = true;
        g_VizPeak[i] = next;
    }
    return moving;
}

// ---- GSMTC (the original's session handling, on its own MTA thread)

static void MediaPostUpdate() {
    if (g_pill && !g_mUnloading) PostMessageW(g_pill, APP_WM_MEDIA, 0, 0);
}

static std::wstring MLower(std::wstring v) {
    std::transform(v.begin(), v.end(), v.begin(), ::towlower);
    return v;
}
static bool IsBrowserAumid(const std::wstring& aumid) {
    if (aumid.empty()) return false;
    static const wchar_t* kBrowsers[] = {L"chrome", L"msedge", L"firefox", L"opera", L"brave", L"vivaldi"};
    std::wstring lower = MLower(aumid);
    for (auto* needle : kBrowsers)
        if (lower.find(needle) != std::wstring::npos) return true;
    return false;
}

// ALL Windows.Media.Control access goes through here - including the session
// manager's change events. Unserialised calls from those event threads raced
// the workers on the same session objects and corrupted the heap inside
// Windows.Media.MediaControl.dll (c0000374, dump of 2026-10-04).
// Every media job runs on its own short thread, but the bodies are
// serialised: session attach/detach, property and playback fetches all touch
// the same WinRT objects and state, and letting them overlap (YouTube raises a
// timeline event about once a second) crashed the host.
static std::mutex g_mWorkMtx;
// Live worker count: shutdown waits for it to reach zero. Detached workers
// still running when the DLL was unloaded executed unmapped code - the
// recurring c0000005 in this thread proxy.
static std::atomic<int> g_mWorkers{0};
template <class F>
static void MediaWorker(F&& fn) {
    if (g_mUnloading) return;
    g_mWorkers++;
    std::thread([fn = std::forward<F>(fn)]() {
        struct Done { ~Done() { g_mWorkers--; } } done;
        if (g_mUnloading) return;
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        {
            std::lock_guard<std::mutex> work(g_mWorkMtx);
            if (!g_mUnloading) {
                try { fn(); } catch (...) {}
            }
        }
        winrt::uninit_apartment();
    }).detach();
}
// One pending fetch of each kind is enough: a burst of change notifications
// collapses into a single run (a change during the run queues one more).
static std::atomic<bool> g_mPropsPending{false}, g_mPlaybackPending{false};

static void MediaFetchSessions();

static void FetchMediaPropertiesAsync() {
    if (g_mPropsPending.exchange(true)) return;
    MediaWorker([]() {
        g_mPropsPending = false;
        GlobalSystemMediaTransportControlsSession session{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); session = g_mCur; }
        if (!session) return;
        std::wstring aumid;
        try { aumid = std::wstring(session.SourceAppUserModelId()); } catch (...) { return; }
        try {
            auto props = session.TryGetMediaPropertiesAsync().get();
            if (!props) return;
            std::vector<BYTE> thumbBytes;
            uint64_t thumbHash = 0, thumbStreamSize = 0;
            if (auto thumbRef = props.Thumbnail()) {
                try {
                    auto stream = thumbRef.OpenReadAsync().get();
                    if (stream) {
                        UINT64 sz = stream.Size();
                        thumbStreamSize = sz;
                        if (sz > 0 && sz < 4 * 1024 * 1024) {
                            DataReader reader(stream);
                            reader.LoadAsync((UINT32)sz).get();
                            thumbBytes.resize((size_t)sz);
                            reader.ReadBytes(winrt::array_view<BYTE>(thumbBytes));
                            reader.DetachStream();
                            for (size_t i = 0; i < thumbBytes.size(); i += 1024) thumbHash = thumbHash * 31 + thumbBytes[i];
                        }
                    }
                } catch (...) { thumbBytes.clear(); thumbStreamSize = 0; }
            }
            if (g_settings.mediaArtFilter) {
                // Browser sessions report the previous track's art for a moment
                // after a change; the original suppresses that. Off by default
                // here: the Action Center shows the art as reported, and so do
                // we unless asked otherwise.
                bool isBrowser = IsBrowserAumid(aumid);
                std::wstring key = std::wstring(props.Title()) + L"\x1f" + std::wstring(props.Artist());
                bool suspect = false;
                {
                    std::lock_guard<std::mutex> lk(g_mediaMtx);
                    bool trackChanged = (key != g_mLastKey);
                    uint64_t prevSize = g_media.thumbSize, prevHash = g_media.thumbHash;
                    g_mLastKey = key;
                    if (g_mArtNewBrowser) {
                        if (thumbStreamSize > 0) { g_mSuspectSize = thumbStreamSize; g_mSuspectHash = thumbHash; g_mArtDelay = true; suspect = true; }
                        g_mArtNewBrowser = false;
                    } else if (trackChanged) {
                        g_mSuspectSize = isBrowser ? prevSize : 0;
                        g_mSuspectHash = isBrowser ? prevHash : 0;
                        g_mArtDelay = isBrowser && prevSize > 0;
                    }
                    if (!suspect && g_mArtDelay && isBrowser) {
                        bool matches = thumbStreamSize > 0 && thumbStreamSize == g_mSuspectSize &&
                                       (g_mSuspectHash == 0 || thumbHash == g_mSuspectHash);
                        if (matches) suspect = true; else g_mArtDelay = false;
                    }
                    if (!suspect && isBrowser && thumbStreamSize == 0 && prevSize > 0) suspect = true;
                }
                if (suspect) { thumbBytes.clear(); thumbHash = 0; thumbStreamSize = 0; }
            }
            {
                std::lock_guard<std::mutex> lk(g_mediaMtx);
                g_media.title = std::wstring(props.Title());
                g_media.artist = std::wstring(props.Artist());
                g_media.hasMedia = !g_media.title.empty() || !g_media.artist.empty();
                g_media.thumb = std::move(thumbBytes);
                g_media.thumbHash = thumbHash;
                g_media.thumbSize = thumbStreamSize;
                g_media.aumid = aumid;
            }
        } catch (...) {}
        MediaFetchSessions();
        MediaPostUpdate();
    });
}

static void MediaOnSessionsChanged();

static void FetchPlaybackInfoAsync() {
    if (g_mPlaybackPending.exchange(true)) return;
    MediaWorker([]() {
        g_mPlaybackPending = false;
        GlobalSystemMediaTransportControlsSession session{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); session = g_mCur; }
        if (!session) return;
        try {
            auto info = session.GetPlaybackInfo();
            if (!info) return;
            bool playing = info.PlaybackStatus() == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing;
            bool wasPlaying = false;
            {
                std::lock_guard<std::mutex> lk(g_mediaMtx);
                wasPlaying = g_media.isPlaying;
                g_media.isPlaying = playing;
            }
            if (!playing && wasPlaying && !g_mUnloading) MediaOnSessionsChanged();
            try { if (auto s = info.IsShuffleActive()) g_mShuffle = s.Value(); } catch (...) {}
            try {
                auto r = info.AutoRepeatMode();
                using RM = winrt::Windows::Media::MediaPlaybackAutoRepeatMode;
                g_mRepeat = !r ? MRepeat::Off : r.Value() == RM::Track ? MRepeat::One : r.Value() == RM::List ? MRepeat::All : MRepeat::Off;
            } catch (...) { g_mRepeat = MRepeat::Off; }
            try {
                auto tl = session.GetTimelineProperties();
                // Null for sessions without a timeline (no exception from the
                // projection): using it read address 0 and killed the host.
                if (!tl) throw winrt::hresult_error(E_POINTER);
                auto ms = [](auto d) { return (int64_t)std::chrono::duration_cast<std::chrono::milliseconds>(d).count(); };
                std::lock_guard<std::mutex> lk(g_mediaMtx);
                g_media.posMs = ms(tl.Position() - tl.StartTime());
                g_media.endMs = ms(tl.EndTime() - tl.StartTime());
                g_media.updatedMs = ms(tl.LastUpdatedTime().time_since_epoch());
            } catch (...) {}
            try {
                if (auto controls = info.Controls()) {
                    std::lock_guard<std::mutex> lk(g_mediaMtx);
                    g_media.canPrev = controls.IsPreviousEnabled();
                    g_media.canNext = controls.IsNextEnabled();
                    g_media.canShuffle = controls.IsShuffleEnabled();
                    g_media.canRepeat = controls.IsRepeatEnabled();
                    g_media.canSeek = controls.IsPlaybackPositionEnabled();
                }
            } catch (...) {}
        } catch (...) {}
        MediaPostUpdate();
    });
}

static void DetachCurrentSession() {
    std::lock_guard<std::mutex> lk(g_mSessionMtx);
    if (!g_mCur) return;
    try {
        if (g_mEvProps.value) { g_mCur.MediaPropertiesChanged(g_mEvProps); g_mEvProps = {}; }
        if (g_mEvPlayback.value) { g_mCur.PlaybackInfoChanged(g_mEvPlayback); g_mEvPlayback = {}; }
        if (g_mEvTimeline.value) { g_mCur.TimelinePropertiesChanged(g_mEvTimeline); g_mEvTimeline = {}; }
    } catch (...) {}
    g_mCur = nullptr;
    g_mRepeat = MRepeat::Off;
    g_mShuffle = false;
    std::lock_guard<std::mutex> lkm(g_mediaMtx);
    g_media.canPrev = g_media.canNext = g_media.canShuffle = g_media.canRepeat = g_media.canSeek = true;
}

static GlobalSystemMediaTransportControlsSession PickBestSession() {
    GlobalSystemMediaTransportControlsSessionManager mgr{nullptr};
    { std::lock_guard<std::mutex> lk(g_mSessionMtx); mgr = g_mMgr; }
    if (!mgr) return nullptr;
    try {
        auto sessions = mgr.GetSessions();
        if (sessions.Size() == 0) return nullptr;
        using S = GlobalSystemMediaTransportControlsSessionPlaybackStatus;
        GlobalSystemMediaTransportControlsSession current{nullptr};
        bool userSwitched = false;
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); current = g_mCur; userSwitched = g_mUserSwitched; }
        GlobalSystemMediaTransportControlsSession playingFirst{nullptr}, firstValid{nullptr};
        bool currentExists = false, currentPlaying = false;
        for (auto const& s : sessions) {
            try {
                if (!s) continue;
                auto pb = s.GetPlaybackInfo();
                if (!pb) continue;
                bool isPlaying = pb.PlaybackStatus() == S::Playing;
                if (!firstValid) firstValid = s;
                if (s == current) { currentExists = true; currentPlaying = isPlaying; }
                if (isPlaying && !playingFirst) playingFirst = s;
            } catch (...) {}
        }
        if (userSwitched) {
            if (currentExists) return current;
            std::lock_guard<std::mutex> lk(g_mSessionMtx);
            g_mUserSwitched = false;
        }
        // autoSwitchSession = 1
        if (currentExists && currentPlaying) return current;
        if (playingFirst && playingFirst != current) return playingFirst;
        if (currentExists) return current;
        return firstValid;
    } catch (...) { return nullptr; }
}

static void AttachToSession(GlobalSystemMediaTransportControlsSession session) {
    if (!session) {
        DetachCurrentSession();
        {
            std::lock_guard<std::mutex> lk(g_mediaMtx);
            g_media = MediaState{};
            g_mLastKey.clear();
            g_mSuspectSize = g_mSuspectHash = 0;
            g_mArtDelay = g_mArtNewBrowser = false;
            g_mSessions.clear();
        }
        g_mHasSession = false;
        MediaPostUpdate();
        return;
    }
    {
        std::lock_guard<std::mutex> lk(g_mSessionMtx);
        if (g_mCur == session && g_mEvProps.value && g_mEvPlayback.value) {
            goto fetch;
        }
    }
    {
        std::wstring appId;
        try { appId = std::wstring(session.SourceAppUserModelId()); } catch (...) {}
        DetachCurrentSession();
        std::lock_guard<std::mutex> lk(g_mediaMtx);
        g_media.thumb.clear();
        g_media.thumbHash = g_media.thumbSize = 0;
        g_mLastKey.clear();
        g_mSuspectSize = g_mSuspectHash = 0;
        g_mArtDelay = false;
        g_mArtNewBrowser = IsBrowserAumid(appId);
    }
    {
        std::lock_guard<std::mutex> lk(g_mSessionMtx);
        g_mCur = session;
        try {
            g_mEvProps = g_mCur.MediaPropertiesChanged([](auto const&, auto const&) { if (!g_mUnloading) FetchMediaPropertiesAsync(); });
            g_mEvPlayback = g_mCur.PlaybackInfoChanged([](auto const&, auto const&) { if (!g_mUnloading) FetchPlaybackInfoAsync(); });
            g_mEvTimeline = g_mCur.TimelinePropertiesChanged([](auto const&, auto const&) { if (!g_mUnloading) FetchPlaybackInfoAsync(); });
        } catch (...) {
            g_mCur = nullptr;
            return;
        }
    }
    g_mHasSession = true;
fetch:
    FetchMediaPropertiesAsync();
    FetchPlaybackInfoAsync();
}

// The flyout's session list: one line per session, like the original's mini
// player rows.
static void MediaFetchSessions() {
    GlobalSystemMediaTransportControlsSessionManager mgr{nullptr};
    GlobalSystemMediaTransportControlsSession cur{nullptr};
    { std::lock_guard<std::mutex> lk(g_mSessionMtx); mgr = g_mMgr; cur = g_mCur; }
    if (!mgr) return;
    std::vector<MediaSessionInfo> out;
    try {
        auto sessions = mgr.GetSessions();
        for (auto const& s : sessions) {
            try {
                if (!s) continue;
                MediaSessionInfo info;
                info.aumid = std::wstring(s.SourceAppUserModelId());
                info.current = (s == cur);
                if (auto pb = s.GetPlaybackInfo())
                    info.playing = pb.PlaybackStatus() == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing;
                if (auto props = s.TryGetMediaPropertiesAsync().get()) {
                    info.title = std::wstring(props.Title());
                    info.artist = std::wstring(props.Artist());
                }
                out.push_back(std::move(info));
            } catch (...) {}
        }
    } catch (...) {}
    std::lock_guard<std::mutex> lk(g_mediaMtx);
    g_mSessions = std::move(out);
}

static void MediaOnSessionsChanged() {
    if (g_mUnloading) return;
    bool forceRefresh = g_mForceRefresh.exchange(false);
    try {
        GlobalSystemMediaTransportControlsSessionManager mgr{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); mgr = g_mMgr; }
        if (mgr) g_mSessionCount.store((int)mgr.GetSessions().Size());
    } catch (...) {}
    if (forceRefresh) { std::lock_guard<std::mutex> lk(g_mSessionMtx); g_mUserSwitched = false; }
    try { AttachToSession(PickBestSession()); } catch (...) {}
}

static void SwitchMediaSession() {
    GlobalSystemMediaTransportControlsSessionManager mgr{nullptr};
    GlobalSystemMediaTransportControlsSession cur{nullptr};
    {
        std::lock_guard<std::mutex> lk(g_mSessionMtx);
        if (!g_mMgr) return;
        mgr = g_mMgr;
        cur = g_mCur;
        g_mUserSwitched = true;
    }
    GlobalSystemMediaTransportControlsSession next{nullptr};
    try {
        auto sessions = mgr.GetSessions();
        int count = (int)sessions.Size();
        if (count <= 1) return;
        int currentIndex = -1;
        if (cur) {
            auto curId = cur.SourceAppUserModelId();
            for (int i = 0; i < count; ++i)
                if (sessions.GetAt(i).SourceAppUserModelId() == curId) { currentIndex = i; break; }
        }
        next = sessions.GetAt((currentIndex + 1) % count);
    } catch (...) { return; }
    if (next) AttachToSession(next);
}

static void SwitchToSessionAumid(const std::wstring& aumid) {
    MediaWorker([aumid]() {
        GlobalSystemMediaTransportControlsSessionManager mgr{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); mgr = g_mMgr; g_mUserSwitched = true; }
        if (!mgr) return;
        try {
            for (auto const& s : mgr.GetSessions())
                if (s && std::wstring(s.SourceAppUserModelId()) == aumid) { AttachToSession(s); return; }
        } catch (...) {}
    });
}

// The original's command numbers: 1 prev, 2 play/pause, 3 next, 5 rewind 5s,
// 6 forward 5s, 7 shuffle toggle, 9 switch session, 10/11/12 repeat off/all/one.
static void SendMediaCommandAsync(int cmd) {
    MediaWorker([cmd]() {
        GlobalSystemMediaTransportControlsSession session{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); session = g_mCur; }
        if (!session) return;
        using RM = winrt::Windows::Media::MediaPlaybackAutoRepeatMode;
        try {
            switch (cmd) {
            case 1: session.TrySkipPreviousAsync().get(); break;
            case 2: {
                auto info = session.GetPlaybackInfo();
                bool playing = info && info.PlaybackStatus() == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing;
                if (playing) session.TryPauseAsync().get(); else session.TryPlayAsync().get();
                break;
            }
            case 3: session.TrySkipNextAsync().get(); break;
            case 5: {
                auto tl = session.GetTimelineProperties();
                // Null for sessions without a timeline (no exception from the
                // projection): using it read address 0 and killed the host.
                if (!tl) throw winrt::hresult_error(E_POINTER);
                auto pos = tl.Position() - std::chrono::seconds(5);
                if (pos.count() < 0) pos = std::chrono::seconds(0);
                session.TryChangePlaybackPositionAsync(pos.count()).get();
                break;
            }
            case 6: {
                auto tl = session.GetTimelineProperties();
                // Null for sessions without a timeline (no exception from the
                // projection): using it read address 0 and killed the host.
                if (!tl) throw winrt::hresult_error(E_POINTER);
                auto pos = tl.Position() + std::chrono::seconds(5);
                if (pos > tl.EndTime()) pos = tl.EndTime();
                session.TryChangePlaybackPositionAsync(pos.count()).get();
                break;
            }
            case 7: {
                bool cur = g_mShuffle.load();
                if (session.TryChangeShuffleActiveAsync(!cur).get()) g_mShuffle = !cur;
                break;
            }
            case 9: SwitchMediaSession(); break;
            case 10: if (session.TryChangeAutoRepeatModeAsync(RM::None).get()) g_mRepeat = MRepeat::Off; break;
            case 11: if (session.TryChangeAutoRepeatModeAsync(RM::List).get()) g_mRepeat = MRepeat::All; break;
            case 12: if (session.TryChangeAutoRepeatModeAsync(RM::Track).get()) g_mRepeat = MRepeat::One; break;
            }
        } catch (...) {}
        MediaPostUpdate();
    });
}

// "Open media app": the original's window search by AUMID / process / title,
// then shell:AppsFolder as the fallback.
static const PROPERTYKEY kPkeyAppUserModelId = {{0x9F4C2855, 0x9F79, 0x4B39, {0xA8, 0xD0, 0xE1, 0xD4, 0x2D, 0xE1, 0xD5, 0xF3}}, 5};

static void MediaOpenApp() {
    MediaWorker([]() {
        std::wstring title, aumid;
        { std::lock_guard<std::mutex> lk(g_mediaMtx); title = g_media.title; aumid = g_media.aumid; }
        struct Search { std::wstring title, aumid; HWND byAumid = nullptr, byProcess = nullptr, byTitle = nullptr; };
        Search s;
        s.title = MLower(title);
        s.aumid = MLower(aumid);
        EnumWindows([](HWND hwnd, LPARAM lp) -> BOOL {
            if (!IsWindowVisible(hwnd)) return TRUE;
            if (GetWindowLongW(hwnd, GWL_STYLE) & WS_CHILD) return TRUE;
            auto* s = reinterpret_cast<Search*>(lp);
            if (!s->byAumid && !s->aumid.empty()) {
                IPropertyStore* pps = nullptr;
                if (SUCCEEDED(SHGetPropertyStoreForWindow(hwnd, IID_PPV_ARGS(&pps)))) {
                    PROPVARIANT var;
                    PropVariantInit(&var);
                    if (SUCCEEDED(pps->GetValue(kPkeyAppUserModelId, &var)) && var.vt == VT_LPWSTR) {
                        std::wstring w = MLower(var.pwszVal);
                        if (w == s->aumid || w.find(s->aumid) != std::wstring::npos || s->aumid.find(w) != std::wstring::npos)
                            s->byAumid = hwnd;
                    }
                    PropVariantClear(&var);
                    pps->Release();
                }
            }
            if (!s->byProcess && !s->aumid.empty()) {
                DWORD pid = 0;
                GetWindowThreadProcessId(hwnd, &pid);
                if (pid) {
                    wchar_t path[MAX_PATH] = {};
                    if (HANDLE h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)) {
                        DWORD sz = MAX_PATH;
                        QueryFullProcessImageNameW(h, 0, path, &sz);
                        CloseHandle(h);
                    }
                    if (path[0]) {
                        std::wstring stem = path;
                        auto slash = stem.find_last_of(L"\\/");
                        if (slash != std::wstring::npos) stem = stem.substr(slash + 1);
                        auto dot = stem.rfind(L'.');
                        if (dot != std::wstring::npos) stem = stem.substr(0, dot);
                        stem = MLower(stem);
                        if (!stem.empty() && (s->aumid.find(stem) != std::wstring::npos || stem.find(s->aumid) != std::wstring::npos))
                            s->byProcess = hwnd;
                    }
                }
            }
            if (!s->byTitle && !s->title.empty()) {
                wchar_t text[512];
                if (GetWindowTextW(hwnd, text, 512) > 0 && MLower(text).find(s->title) != std::wstring::npos)
                    s->byTitle = hwnd;
            }
            return TRUE;
        }, reinterpret_cast<LPARAM>(&s));
        HWND target = s.byAumid ? s.byAumid : s.byProcess ? s.byProcess : s.byTitle;
        if (target) {
            if (IsIconic(target)) ShowWindow(target, SW_RESTORE);
            SetForegroundWindow(target);
            BringWindowToTop(target);
            return;
        }
        if (!aumid.empty()) {
            std::wstring shellPath = L"shell:AppsFolder\\" + aumid;
            ShellExecuteW(nullptr, L"open", shellPath.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        }
    });
}

static DWORD WINAPI MediaThreadProc(void*) {
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        auto op = GlobalSystemMediaTransportControlsSessionManager::RequestAsync();
        while (op.Status() == winrt::Windows::Foundation::AsyncStatus::Started) {
            if (WaitForSingleObject(g_mStop, 50) == WAIT_OBJECT_0) { winrt::uninit_apartment(); return 0; }
        }
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); g_mMgr = op.GetResults(); }
        g_mEvSessions = g_mMgr.SessionsChanged([](auto const&, auto const&) { MediaWorker([] { MediaOnSessionsChanged(); }); });
        g_mEvCurrent = g_mMgr.CurrentSessionChanged([](auto const&, auto const&) { MediaWorker([] { MediaOnSessionsChanged(); }); });
        MediaWorker([] { MediaOnSessionsChanged(); });
        if (WaitForSingleObject(g_mStop, 2000) == WAIT_TIMEOUT && !g_mUnloading) {
            g_mForceRefresh = true;
            MediaWorker([] { MediaOnSessionsChanged(); });
        }
        WaitForSingleObject(g_mStop, INFINITE);
        std::lock_guard<std::mutex> teardown(g_mWorkMtx);   // no worker mid-call while we detach
        try { if (g_mEvSessions.value) g_mMgr.SessionsChanged(g_mEvSessions); } catch (...) {}
        try { if (g_mEvCurrent.value) g_mMgr.CurrentSessionChanged(g_mEvCurrent); } catch (...) {}
        DetachCurrentSession();
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); g_mMgr = nullptr; }
        winrt::uninit_apartment();
    } catch (...) {
        FileLog(L"media thread: exception");
    }
    return 0;
}

// ---- album art decode (WIC -> GDI+), on the UI thread when the hash changes

static bool DecodeImageToBGRA(const std::vector<BYTE>& bytes, std::vector<BYTE>& out, int& w, int& h) {
    if (bytes.empty()) return false;
    IWICImagingFactory* factory = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))) || !factory)
        return false;
    IStream* stream = SHCreateMemStream(bytes.data(), (UINT)bytes.size());
    if (!stream) { factory->Release(); return false; }
    bool ok = false;
    IWICBitmapDecoder* decoder = nullptr;
    if (SUCCEEDED(factory->CreateDecoderFromStream(stream, nullptr, WICDecodeMetadataCacheOnDemand, &decoder))) {
        IWICBitmapFrameDecode* frame = nullptr;
        if (SUCCEEDED(decoder->GetFrame(0, &frame))) {
            IWICFormatConverter* conv = nullptr;
            if (SUCCEEDED(factory->CreateFormatConverter(&conv))) {
                if (SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppPBGRA, WICBitmapDitherTypeNone, nullptr, 0.0,
                                               WICBitmapPaletteTypeMedianCut))) {
                    UINT cw = 0, ch = 0;
                    conv->GetSize(&cw, &ch);
                    if (cw > 0 && ch > 0 && cw < 8192 && ch < 8192) {
                        out.resize((size_t)cw * ch * 4);
                        if (SUCCEEDED(conv->CopyPixels(nullptr, cw * 4, (UINT)out.size(), out.data()))) {
                            w = (int)cw; h = (int)ch; ok = true;
                        }
                    }
                }
                conv->Release();
            }
            frame->Release();
        }
        decoder->Release();
    }
    stream->Release();
    factory->Release();
    return ok;
}

static void MediaUpdateArt(const std::vector<BYTE>& bytes, uint64_t hash) {
    if (hash == g_mShownThumbHash) return;
    g_mShownThumbHash = hash;
    delete g_mArt;
    g_mArt = nullptr;
    std::vector<BYTE> pixels;
    int w = 0, h = 0;
    if (DecodeImageToBGRA(bytes, pixels, w, h)) {
        g_mArtPixels = std::move(pixels);
        g_mArt = new Bitmap(w, h, w * 4, PixelFormat32bppPARGB, g_mArtPixels.data());
    }
}

// ---- UI-thread refresh (APP_WM_MEDIA): copy state, re-measure, relayout

static void RelayoutPill();   // in the tail

static void MediaSyncViz(HWND pill) {
    bool want = g_settings.mediaViz && MediaIslandActive() && g_mHasSession.load();
    if (want && !g_CaptureRunning.load()) {
        StartVizCaptureThread();
        SetTimer(pill, IDT_MVIZ, 16, nullptr);
        SetTimer(pill, IDT_MTIME, 500, nullptr);
    } else if (!want && g_CaptureRunning.load()) {
        std::thread([] { StopVizCaptureThread(); }).detach();
        KillTimer(pill, IDT_MVIZ);
        KillTimer(pill, IDT_MTIME);
        for (int i = 0; i < kMVizBars; i++) g_VizPeak[i] = g_VizTarget[i] = 0.f;
    }
}

static void MediaRefreshUi(HWND pill) {
    std::wstring title, artist;
    bool hasMedia, playing, canPrev, canNext;
    std::vector<BYTE> thumb;
    uint64_t hash;
    {
        std::lock_guard<std::mutex> lk(g_mediaMtx);
        title = g_media.title; artist = g_media.artist;
        hasMedia = g_media.hasMedia; playing = g_media.isPlaying;
        canPrev = g_media.canPrev; canNext = g_media.canNext;
        thumb = g_media.thumb; hash = g_media.thumbHash;
    }
    bool hasSession = g_mHasSession.load();
    // Placeholders, as the original: no session -> waiting text; a session
    // without a title -> "untitled".
    std::wstring showTitle = !hasSession ? kMNoMediaTitle : title.empty() ? kMEmptyTitle : title;
    std::wstring showArtist = !hasSession ? kMNoMediaArtist : artist.empty() ? kMEmptyArtist : artist;
    int oldW = MediaSectionW();
    bool textChanged = showTitle != g_mTitle || showArtist != g_mArtist;
    g_mTitle = showTitle;
    g_mArtist = showArtist;
    g_mPlaying = playing;
    g_mHasMedia = hasMedia;
    g_mCanPrev = canPrev;
    g_mCanNext = canNext;
    if (textChanged) {
        g_mTitleW = MediaMeasure(g_mTitle, kMTitleSize);
        g_mArtistW = MediaMeasure(g_mArtist, kMArtistSize);
        MediaResetScroll();
        int viewW = MediaTextTargetW();
        g_mScroll.textWidth = g_mTitleW;
        g_mScroll.viewWidth = viewW;
        g_mScroll.active = g_mTitleW > viewW + 2.0;
        if (g_mScroll.active) SetTimer(pill, IDT_MSCROLL, 16, nullptr);
        else KillTimer(pill, IDT_MSCROLL);
    }
    MediaUpdateArt(thumb, hasSession ? hash : 0);
    MediaSyncViz(pill);
    (void)oldW;
    if (g_mTextWShown < 0.0f) g_mTextWShown = (float)MediaTextTargetW();
    if (MediaTextTargetW() != MediaTextW()) SetTimer(pill, IDT_MWIDTH, 12, nullptr);
    RenderPill();
    if (g_reveal > 0.0 && g_flyoutContent == FC_MEDIA) RenderFlyout(255);
}

// ---- drawing

// Bar colour by level: the island ink at rest, the accent at full scale. The
// path runs through a dark version of the accent rather than a straight RGB
// blend, so the hue is the accent's the whole way and the middle never turns
// olive; the ink-to-dark-green half eases in early.
static Color VizBarColor(float v) {
    // Quiet bars share the lock section's "off" bullet tone, so the two idle
    // states read as one family. From there the colour goes STRAIGHT to the
    // accent (no darker stop in between - that dipped through a near-black
    // that killed the contrast on the glass) while the alpha rises to solid,
    // so a louder band gets both greener and more present.
    const Color rest(140, 66, 66, 74);
    if (v <= 0.01f) return rest;
    const Color accent = LevelColor(100);
    auto L = [](BYTE p, BYTE q, float k) { return (BYTE)(p + (q - p) * k + 0.5f); };
    float t = std::max(0.f, std::min(1.f, (v - 0.15f) / 0.65f));
    t = t * (2.0f - t);   // ease-out: the colour arrives early
    return Color(L(rest.GetA(), 255, t), L(rest.GetR(), accent.GetR(), t), L(rest.GetG(), accent.GetG(), t),
                 L(rest.GetB(), accent.GetB(), t));
}

// The pill's mini spectrum: black ink at rest easing to the accent at full
// scale (the flyout's larger spectrum keeps the grey ramp of VizBarColor).
static Color MiniVizColor(float v) {
    const Color accent = LevelColor(100);
    auto L = [](BYTE p, BYTE q, float k) { return (BYTE)(p + (q - p) * k + 0.5f); };
    float t = std::max(0.f, std::min(1.f, (v - 0.15f) / 0.65f));
    t = t * (2.0f - t);
    return Color(255, L(kInk.GetR(), accent.GetR(), t), L(kInk.GetG(), accent.GetG(), t),
                 L(kInk.GetB(), accent.GetB(), t));
}

static RectF MediaButtonRect(int x, int h, int i) {
    return RectF((REAL)(x + MediaButtonsX() + i * kMBtn), (REAL)((h - kMBtn) / 2.0f), (REAL)kMBtn, (REAL)kMBtn);
}

static void PaintMediaSection(Graphics& g, int x, int w, int h) {
    (void)w;
    // Album art: rounded 32px, the empty glyph when there is none, the pause
    // overlay when there is media but it is not playing.
    RectF art((REAL)(x + MediaArtX()), (REAL)((h - kMArt) / 2.0f), (REAL)kMArt, (REAL)kMArt);
    GraphicsPath artPath;
    RoundedRectPath(artPath, art.X, art.Y, art.Width, art.Height, kMArtRadius);
    if (g_mArt) {
        GraphicsState st = g.Save();
        g.SetClip(&artPath, CombineModeIntersect);
        g.SetInterpolationMode(InterpolationModeHighQualityBicubic);
        // cover-fit
        REAL sw = (REAL)g_mArt->GetWidth(), sh = (REAL)g_mArt->GetHeight();
        REAL scale = std::max(art.Width / sw, art.Height / sh);
        REAL dw = sw * scale, dh = sh * scale;
        g.DrawImage(g_mArt, art.X + (art.Width - dw) / 2, art.Y + (art.Height - dh) / 2, dw, dh);
        g.Restore(st);
        if (!g_mPlaying && g_mHasMedia) {
            SolidBrush shade(Color(kMPauseOverlayAlpha, 0, 0, 0));
            g.FillPath(&shade, &artPath);
            MediaDrawGlyph(kMGlyphPauseOverlay, (REAL)kMPauseOverlayIcon, art.X + art.Width / 2,
                           art.Y + art.Height / 2, Color(255, 255, 255, 255));
        }
    } else {
        MediaDrawGlyph(kMGlyphEmptyArt, 16.0f, art.X + art.Width / 2, art.Y + art.Height / 2,
                       Color(255, 140, 140, 140));
    }

    // Text stack: artist (10pt, 80%) above, title (13pt) below, spacing 2 -
    // swapTitleArtist as configured. The title bounces when it is wider than
    // the area.
    const REAL artistH = 14.0f, titleH = 18.0f;
    REAL stackH = artistH + kMTextSpacing + titleH;
    REAL textX = (REAL)(x + MediaTextX());
    REAL textW = (REAL)MediaTextW();
    REAL top = (h - stackH) / 2.0f;
    if (textW > 0.0f) {
        // Artist, then the mini spectrum right after it (the name gives way,
        // clipped, when the column is too narrow for both).
        REAL miniW = (REAL)MediaMiniVizW();
        REAL artistBox = g_settings.mediaViz ? std::max(0.0f, textW - miniW - kMMiniPad) : textW;
        MediaDrawText(g_mArtist, MediaTextFormat(kMArtistSize), textX, top, artistBox, artistH, Color(204, 0, 0, 0));
        if (g_settings.mediaViz) {
            REAL bx = textX + std::min(g_mArtistW, artistBox) + kMMiniPad;
            // Bottom-aligned on the artist line's baseline, rising upward.
            REAL base = top + MediaArtistBaseline(artistH);
            SolidBrush fill(kInk);
            for (int i = 0; i < kMMiniBars; i++) {
                // Linear resample of the 10 bands onto 7 bars.
                float pos = (float)i * (kMVizBars - 1) / (float)(kMMiniBars - 1);
                int lo = (int)pos;
                int hi = std::min(lo + 1, kMVizBars - 1);
                float fr = pos - (float)lo;
                REAL v = g_VizPeak[lo] * (1.0f - fr) + g_VizPeak[hi] * fr;
                v = std::max(0.f, std::min(1.f, v));
                REAL bh = 1.0f + ((REAL)kMMiniH - 1.0f) * v;
                g.FillRectangle(&fill, bx + i * (kMMiniBar + kMMiniGap), base - bh, (REAL)kMMiniBar, bh);
            }
        }
        REAL titleTop = top + artistH + kMTextSpacing;
        if (g_textRt) {
            D2D1_RECT_F clip = {textX, titleTop, textX + textW, titleTop + titleH};
            g_textRt->PushAxisAlignedClip(clip, D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
            MediaDrawText(g_mTitle, MediaTextFormat(kMTitleSize), textX - (REAL)g_mScroll.offset, titleTop,
                          std::max(textW, g_mTitleW) + 4.0f, titleH, kInk);
            g_textRt->PopAxisAlignedClip();
        }
    }

}

// The media content of the shared flyout, in the manner of the iPhone's
// Dynamic Island / Galaxy Now Bar media panel: album art with title and
// artist beside it and a small live spectrum at the right, a seek bar with
// elapsed / remaining times under them, and the transport - previous,
// play-pause, next - centred below, with the session switch at the right end.
// No title header; the panel opens left-aligned to the island, wherever the
// island's left edge currently is.

static const int kMPanelPad = 20;
static const int kMPanelArt = 56;
static const REAL kMPanelArtRadius = 14.0f;
static const int kMPanelArtTop = 18;
static const int kMPanelBarTop = 92;       // seek bar
static const int kMPanelBarH = 4;
static const int kMPanelTimeTop = 100;
static const int kMPanelBtnTop = 122;
static const int kMPanelBtn = 36;
static const int kMPanelBtnGap = 20;
static const int kMPanelH = 174;

static int g_mpHover = -1, g_mpPress = -1;   // panel control under the pointer: 0 prev 1 play 2 next 3 sessions 4 seek bar

static int MediaRows() { return 1; }
static int MediaFlyoutH() { return kMPanelH; }

static std::wstring MediaAppName(const std::wstring& aumid) {
    std::wstring s = aumid;
    auto bang = s.find(L'!');
    if (bang != std::wstring::npos) s = s.substr(0, bang);
    auto us = s.find(L'_');
    if (us != std::wstring::npos) s = s.substr(0, us);
    auto dot = s.rfind(L'.');
    if (dot != std::wstring::npos && dot + 1 < s.size()) {
        std::wstring ext = MLower(s.substr(dot + 1));
        s = (ext == L"exe") ? s.substr(0, dot) : s.substr(dot + 1);
    }
    return s;
}

// Timeline as of now: the reported position advanced by the time since the
// report while playing.
static void MediaTimeline(int64_t& posMs, int64_t& endMs) {
    int64_t pos, end, updated;
    bool playing;
    {
        std::lock_guard<std::mutex> lk(g_mediaMtx);
        pos = g_media.posMs; end = g_media.endMs; updated = g_media.updatedMs; playing = g_media.isPlaying;
    }
    if (playing && updated > 0) {
        int64_t nowMs = std::chrono::duration_cast<std::chrono::milliseconds>(
                            winrt::clock::now().time_since_epoch()).count();
        pos += nowMs - updated;
    }
    if (end > 0 && pos > end) pos = end;
    if (pos < 0) pos = 0;
    posMs = pos;
    endMs = end;
}

static std::wstring MediaClock(int64_t ms) {
    int64_t s = ms / 1000;
    wchar_t buf[32];
    if (s >= 3600) swprintf_s(buf, L"%lld:%02lld:%02lld", s / 3600, (s / 60) % 60, s % 60);
    else swprintf_s(buf, L"%lld:%02lld", s / 60, s % 60);
    return buf;
}

static RectF MediaPanelButtonRect(int width, int i) {
    // prev / play / next centred; the sessions button sits at the right pad.
    REAL groupW = (REAL)(kMPanelBtn * 3 + kMPanelBtnGap * 2);
    REAL left = (width - groupW) / 2.0f;
    if (i == 3) return RectF((REAL)(width - kMPanelPad - kMPanelBtn), (REAL)kMPanelBtnTop, (REAL)kMPanelBtn, (REAL)kMPanelBtn);
    return RectF(left + i * (kMPanelBtn + kMPanelBtnGap), (REAL)kMPanelBtnTop, (REAL)kMPanelBtn, (REAL)kMPanelBtn);
}
static RectF MediaPanelSeekRect(int width) {
    return RectF((REAL)kMPanelPad, (REAL)kMPanelBarTop, (REAL)(width - kMPanelPad * 2), (REAL)kMPanelBarH);
}

static void PaintMediaRows(Graphics& g, int width) {
    // Album art
    RectF art((REAL)kMPanelPad, (REAL)kMPanelArtTop, (REAL)kMPanelArt, (REAL)kMPanelArt);
    GraphicsPath artPath;
    RoundedRectPath(artPath, art.X, art.Y, art.Width, art.Height, kMPanelArtRadius);
    if (g_mArt) {
        GraphicsState st = g.Save();
        g.SetClip(&artPath, CombineModeIntersect);
        g.SetInterpolationMode(InterpolationModeHighQualityBicubic);
        REAL sw = (REAL)g_mArt->GetWidth(), sh = (REAL)g_mArt->GetHeight();
        REAL scale = std::max(art.Width / sw, art.Height / sh);
        REAL dw = sw * scale, dh = sh * scale;
        g.DrawImage(g_mArt, art.X + (art.Width - dw) / 2, art.Y + (art.Height - dh) / 2, dw, dh);
        g.Restore(st);
    } else {
        SolidBrush plate(Color(28, 0, 0, 0));
        g.FillPath(&plate, &artPath);
        MediaDrawGlyph(kMGlyphEmptyArt, 22.0f, art.X + art.Width / 2, art.Y + art.Height / 2, kInkFaint);
    }

    // Title / artist beside the art; the spectrum takes the right end.
    const REAL vizW = (REAL)(kMVizBars * kMVizBarW + (kMVizBars - 1) * kMVizBarGap);
    REAL textLeft = art.X + art.Width + 14.0f;
    REAL textW = (REAL)width - kMPanelPad - vizW - 16.0f - textLeft;
    std::wstring title = FitText(g_mTitle, textW, TS_STRONG);
    std::wstring artist = FitText(g_mArtist, textW, TS_CAPTION);
    DrawUiText(title.c_str(), TS_STRONG, TXA_LEFT, textLeft, art.Y + 8, textW, 22, kInk);
    DrawUiText(artist.c_str(), TS_CAPTION, TXA_LEFT, textLeft, art.Y + 31, textW, 18, kInkSoft);

    // Live spectrum, the pill's bars at a slightly taller zone.
    {
        const REAL w = (REAL)kMVizBarW;
        const REAL maxH = 22.0f;
        REAL bx = (REAL)width - kMPanelPad - vizW;
        REAL cy = art.Y + art.Height / 2;
        for (int i = 0; i < kMVizBars; i++) {
            REAL v = std::max(0.f, std::min(1.f, g_VizPeak[i]));
            REAL bh = w + (maxH - w) * v;
            SolidBrush fill(VizBarColor(v));
            GraphicsPath p;
            RoundedRectPath(p, bx + i * (kMVizBarW + kMVizBarGap), cy - bh / 2, w, bh, w * 0.5f);
            g.FillPath(&fill, &p);
        }
    }

    // Seek bar with elapsed / remaining.
    int64_t posMs = 0, endMs = 0;
    MediaTimeline(posMs, endMs);
    RectF seek = MediaPanelSeekRect(width);
    bool seekHover = (g_mpHover == 4);
    REAL barH = seekHover ? seek.Height + 2 : seek.Height;
    REAL barY = seek.Y + (seek.Height - barH) / 2;
    {
        GraphicsPath track;
        RoundedRectPath(track, seek.X, barY, seek.Width, barH, barH / 2);
        SolidBrush trackFill(kTrack);
        g.FillPath(&trackFill, &track);
        if (endMs > 0) {
            REAL fillW = seek.Width * (REAL)((double)posMs / (double)endMs);
            if (fillW >= barH) {
                GraphicsPath fill;
                RoundedRectPath(fill, seek.X, barY, fillW, barH, barH / 2);
                SolidBrush inkFill(seekHover ? kInk : kInkSoft);
                g.FillPath(&inkFill, &fill);
            }
        }
    }
    if (endMs > 0) {
        std::wstring elapsed = MediaClock(posMs);
        std::wstring remaining = L"-" + MediaClock(endMs - posMs);
        DrawUiText(elapsed.c_str(), TS_CAPTION, TXA_LEFT, seek.X, (REAL)kMPanelTimeTop, 80, 16, kInkSoft);
        DrawUiText(remaining.c_str(), TS_CAPTION, TXA_RIGHT, seek.X + seek.Width - 80, (REAL)kMPanelTimeTop, 80, 16, kInkSoft);
    }

    // Transport. Same grammar as the pill used to have: white plate on hover,
    // brighter and a smaller glyph while pressed, faint ink when unavailable.
    const wchar_t* glyphs[4] = {kMGlyphPrev, g_mPlaying ? kMGlyphPause : kMGlyphPlay, kMGlyphNext, kMGlyphSessions};
    const REAL sizes[4] = {14.0f, 18.0f, 14.0f, 14.0f};
    bool enabled[4] = {g_mCanPrev, true, g_mCanNext, g_mSessionCount.load() > 1};
    for (int i = 0; i < 4; i++) {
        RectF r = MediaPanelButtonRect(width, i);
        bool pressed = (i == g_mpPress && i == g_mpHover && enabled[i]);
        if (i == g_mpHover && enabled[i]) {
            GraphicsPath plate;
            RoundedRectPath(plate, r.X, r.Y, r.Width, r.Height, 10.0f);
            SolidBrush fill(Color(pressed ? 125 : 70, 255, 255, 255));
            g.FillPath(&fill, &plate);
        }
        MediaDrawGlyph(glyphs[i], pressed ? sizes[i] * 0.86f : sizes[i], r.X + r.Width / 2, r.Y + r.Height / 2,
                       enabled[i] ? kInk : kInkFaint);
    }
}

// ---- panel input, in plate coordinates

static int MediaPanelControlAt(int x, int y) {
    if (g_reveal < 0.999) return -1;
    int width = kFlyoutW;
    for (int i = 0; i < 4; i++) {
        RectF r = MediaPanelButtonRect(width, i);
        if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height) return i;
    }
    RectF seek = MediaPanelSeekRect(width);
    if (x >= seek.X && x < seek.X + seek.Width && y >= seek.Y - 8 && y < seek.Y + seek.Height + 8) return 4;
    return -1;
}

static void MediaFlyoutMouseMove(int x, int y) {
    int c = MediaPanelControlAt(x, y);
    if (c != g_mpHover) { g_mpHover = c; RenderFlyout(255); }
}
static void MediaFlyoutLeave() {
    if (g_mpHover != -1 || g_mpPress != -1) {
        g_mpHover = g_mpPress = -1;
        if (g_reveal > 0.0 && g_flyoutContent == FC_MEDIA) RenderFlyout(255);
    }
}
static void MediaFlyoutButtonDown(int x, int y) {
    g_mpPress = MediaPanelControlAt(x, y);
    if (g_mpPress >= 0) RenderFlyout(255);
}

static void MediaSeekTo(double ratio) {
    MediaWorker([ratio]() {
        GlobalSystemMediaTransportControlsSession session{nullptr};
        { std::lock_guard<std::mutex> lk(g_mSessionMtx); session = g_mCur; }
        if (!session) return;
        try {
            auto tl = session.GetTimelineProperties();
            // Null for sessions without a timeline (no exception from the
            // projection): using it read address 0 and killed the host.
            if (!tl) throw winrt::hresult_error(E_POINTER);
            auto span = tl.EndTime() - tl.StartTime();
            auto target = tl.StartTime() + std::chrono::duration_cast<winrt::Windows::Foundation::TimeSpan>(span * ratio);
            session.TryChangePlaybackPositionAsync(target.count()).get();
        } catch (...) {}
        FetchPlaybackInfoAsync();
    });
}

static void MediaFlyoutClick(int x, int y) {
    int c = MediaPanelControlAt(x, y);
    int pressed = g_mpPress;
    g_mpPress = -1;
    if (c < 0 || c != pressed) { RenderFlyout(255); return; }
    switch (c) {
    case 0: if (g_mCanPrev) SendMediaCommandAsync(1); break;
    case 1: SendMediaCommandAsync(2); break;
    case 2: if (g_mCanNext) SendMediaCommandAsync(3); break;
    case 3: if (g_mSessionCount.load() > 1) SendMediaCommandAsync(9); break;
    case 4: {
        RectF seek = MediaPanelSeekRect(kFlyoutW);
        double ratio = (x - seek.X) / seek.Width;
        if (ratio < 0.0) ratio = 0.0;
        if (ratio > 1.0) ratio = 1.0;
        MediaSeekTo(ratio);
        break;
    }
    }
    RenderFlyout(255);
}

// ---- input on the pill (no controls there any more; the panel has them)

// The panel opens from the album art only; the rest of the section (text,
// spectrum) is inert to hover, so sweeping across the title does not pop it.
static bool MediaHoverOpensPanel(int px, int py) {
    int top = (PillH() - kMArt) / 2;
    return px >= MediaArtX() - 4 && px < MediaArtX() + kMArt + 4 && py >= top - 4 && py < top + kMArt + 4;
}
static int MediaButtonAt(int, int) { return -1; }
static void MediaHandleMouseMove(int, int) {}
static void MediaHandleLeave() {}
static bool MediaHandleButtonDown(int, int) { return false; }
static bool MediaButtonPressed() { return false; }
static void MediaHandleButtonUp(int, int) {}

// Mouse wheel on the player: switch tracks (the original's "switch_tracks").
static void MediaHandleWheel(int delta) {
    if (delta > 0) SendMediaCommandAsync(1);
    else if (delta < 0) SendMediaCommandAsync(3);
}

// Right click: the original's context menu, as a classic popup. Item order and
// labels are the configured ones.
static void MediaShowContextMenu(HWND hwnd, POINT screen) {
    bool canPrev, canNext, canShuffle, canRepeat, canSeek;
    {
        std::lock_guard<std::mutex> lk(g_mediaMtx);
        canPrev = g_media.canPrev; canNext = g_media.canNext; canShuffle = g_media.canShuffle;
        canRepeat = g_media.canRepeat; canSeek = g_media.canSeek;
    }
    MRepeat rep = g_mRepeat.load();
    bool shuffle = g_mShuffle.load();
    HMENU menu = CreatePopupMenu();
    HMENU repeat = CreatePopupMenu();
    auto add = [](HMENU m, UINT id, const wchar_t* label, bool enabled, bool checked = false) {
        AppendMenuW(m, MF_STRING | (enabled ? 0 : MF_GRAYED) | (checked ? MF_CHECKED : 0), id, label);
    };
    add(repeat, 10, L"Repeat off", canRepeat, rep == MRepeat::Off);
    add(repeat, 11, L"Repeat all", canRepeat, rep == MRepeat::All);
    add(repeat, 12, L"Repeat one", canRepeat, rep == MRepeat::One);
    AppendMenuW(menu, MF_POPUP | (canRepeat ? 0 : MF_GRAYED), (UINT_PTR)repeat, L"Repeat");
    add(menu, 7, shuffle ? L"Shuffle on" : L"Shuffle off", canShuffle, shuffle);
    add(menu, 6, L"Forward 5s", canSeek);
    add(menu, 5, L"Rewind 5s", canSeek);
    add(menu, 3, L"Next Track", canNext);
    add(menu, 1, L"Previous Track", canPrev);
    add(menu, 9, L"Switch Sessions", g_mSessionCount.load() > 1);
    add(menu, 20, L"Open media app", g_mHasSession.load());
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    add(menu, 21, L"Open Windhawk", true);
    SetForegroundWindow(hwnd);
    UINT cmd = (UINT)TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_LEFTALIGN,
                                      screen.x, screen.y, hwnd, nullptr);
    PostMessageW(hwnd, WM_NULL, 0, 0);
    DestroyMenu(menu);
    if (cmd == 20) MediaOpenApp();
    else if (cmd == 21) ShellExecuteW(nullptr, L"open", L"C:\\Program Files\\Windhawk\\windhawk.exe", nullptr, nullptr, SW_SHOWNORMAL);
    else if (cmd != 0) SendMediaCommandAsync((int)cmd);
}

// ---- timers and lifetime, on the pill's thread

static void MediaInit(HWND pill) {
    if (!MediaIslandActive()) return;
    InitTextStack();   // MediaMeasure needs the DirectWrite factory
    g_mTitle = kMNoMediaTitle;
    g_mArtist = kMNoMediaArtist;
    g_mTitleW = MediaMeasure(g_mTitle, kMTitleSize);
    g_mArtistW = MediaMeasure(g_mArtist, kMArtistSize);
    g_mTextWShown = (float)MediaTextTargetW();
    g_mStop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_mThread = CreateThread(nullptr, 0, MediaThreadProc, nullptr, 0, nullptr);
    FileLog(L"media section: thread %p", g_mThread);
    (void)pill;
}

static void MediaShutdown() {
    g_mUnloading = true;
    if (g_mStop) SetEvent(g_mStop);
    if (g_mThread) { WaitForSingleObject(g_mThread, 5000); CloseHandle(g_mThread); g_mThread = nullptr; }
    if (g_mStop) { CloseHandle(g_mStop); g_mStop = nullptr; }
    for (int i = 0; i < 300 && g_mWorkers.load() > 0; i++) Sleep(10);   // up to 3 s
    if (g_mWorkers.load() > 0) FileLog(L"media: %d workers still running at shutdown", g_mWorkers.load());
    Sleep(30);   // let the last ones leave the thread proxy
    StopVizCaptureThread();
    delete g_mArt;
    g_mArt = nullptr;
}

static bool MediaOnTimer(HWND hwnd, WPARAM id) {
    if (id == IDT_MSCROLL) {
        MediaTickScroll(g_mScroll);
        if (!g_mScroll.active) KillTimer(hwnd, IDT_MSCROLL);
        RenderPill();
        return true;
    }
    if (id == IDT_MVIZ) {
        if (VizStep()) {
            RenderPill();
            if (g_reveal > 0.0 && g_flyoutContent == FC_MEDIA) RenderFlyout(255);
        }
        return true;
    }
    if (id == IDT_MTIME) {
        if (g_reveal > 0.0 && g_flyoutContent == FC_MEDIA) RenderFlyout(255);
        return true;
    }
    if (id == IDT_MWIDTH) {
        // Ease-out: a fifth of the remaining distance per 12ms frame, so the
        // width settles in roughly a quarter second.
        float target = (float)MediaTextTargetW();
        float diff = target - g_mTextWShown;
        if (fabsf(diff) < 0.5f) {
            g_mTextWShown = target;
            KillTimer(hwnd, IDT_MWIDTH);
        } else {
            g_mTextWShown += diff * 0.2f;
        }
        RelayoutPill();
        return true;
    }
    return false;
}

// ================================================================= lock section
//
// The lock section of the island: a square area at the left end of the single
// pill with three small bullets in a row - Num Lock, Caps Lock, Scroll Lock, in
// that fixed order - like the traffic lights in a macOS title bar. Off is a
// low-contrast grey, on is the widget accent (the battery's "plenty" green). No
// ring, no labels. A bullet turning on pops (scale up, settle back) and flashes
// toward white on the way; one turning off simply fades to grey. Hovering the
// section shows the shared flyout with the three keys spelled out; a row click
// toggles that key.

static const int kLockCount = 3;
static const int kLockVks[kLockCount] = {VK_NUMLOCK, VK_CAPITAL, VK_SCROLL};
static const wchar_t* const kLockNames[kLockCount] = {L"Num", L"Caps", L"Scroll"};
static const REAL kLockBulletD = 6.0f;      // bullet diameter, at rest
static const REAL kLockBulletGap = 7.0f;    // space between bullets
static const REAL kLockPopScale = 1.6f;     // peak of the pop

static bool g_lockState[kLockCount] = {false, false, false};
static bool g_lockKnown = false;
// Per-bullet transition progress: <0 idle, 0..1 running - and which way it
// went. Turning on pops and flashes toward white; turning off only fades.
static float g_lockPop[kLockCount] = {-1.0f, -1.0f, -1.0f};
static bool g_lockPopOn[kLockCount] = {false, false, false};

#define IDT_LPOLL 8
#define IDT_LPOP  9

// ---- geometry: the section is a square, as tall as the pill

static bool LockIslandActive() { return g_settings.lockIsland; }
static int LockSectionW() { return LockIslandActive() ? PillH() : 0; }

// ---- state

// Toggle-key state as Windows reports it. The thread's key table is refreshed
// as it pumps messages, and this thread pumps timers all the time, so a plain
// GetKeyState poll follows physical and programmatic toggles alike.
static bool ReadLockState(bool out[kLockCount]) {
    bool changed = false;
    for (int i = 0; i < kLockCount; i++) {
        bool on = (GetKeyState(kLockVks[i]) & 1) != 0;
        if (on != out[i]) changed = true;
        out[i] = on;
    }
    return changed;
}

static void ToggleLockKey(int index) {
    if (index < 0 || index >= kLockCount) return;
    INPUT in[2] = {};
    in[0].type = INPUT_KEYBOARD;
    in[0].ki.wVk = (WORD)kLockVks[index];
    in[0].ki.dwFlags = KEYEVENTF_EXTENDEDKEY;
    in[1] = in[0];
    in[1].ki.dwFlags |= KEYEVENTF_KEYUP;
    SendInput(2, in, sizeof(INPUT));
}

// ---- drawing

static Color LockBulletColor(bool on) {
    // Off: the faint ink the other sections use for idle icons - muted next to
    // the accent, but still a visible dot on the glass (a 70-alpha black
    // disappeared over dark wallpaper). On: the widget accent.
    return on ? LevelColor(100) : Color(140, 66, 66, 74);
}

static Color MixColor(const Color& a, const Color& b, float t) {
    if (t < 0.0f) t = 0.0f;
    if (t > 1.0f) t = 1.0f;
    auto mix = [t](BYTE x, BYTE y) { return (BYTE)(x + (y - x) * t + 0.5f); };
    return Color(mix(a.GetA(), b.GetA()), mix(a.GetR(), b.GetR()), mix(a.GetG(), b.GetG()),
                 mix(a.GetB(), b.GetB()));
}

static void DrawLockBulletColored(Graphics& g, REAL cx, REAL cy, REAL d, const Color& color) {
    SolidBrush brush(color);
    g.FillEllipse(&brush, cx - d / 2, cy - d / 2, d, d);
}

static void DrawLockBullet(Graphics& g, REAL cx, REAL cy, REAL d, bool on) {
    DrawLockBulletColored(g, cx, cy, d, LockBulletColor(on));
}

// Draws key i's bullet with its transition applied - the same pop and fade
// wherever the bullet appears (the island and the flyout tiles alike).
static void DrawLockKeyBullet(Graphics& g, int i, REAL cx, REAL cy, REAL restD) {
    REAL d = restD;
    Color color = LockBulletColor(g_lockState[i]);
    if (g_lockPop[i] >= 0.0f) {
        float p = g_lockPop[i];
        float ease = 1.0f - (1.0f - p) * (1.0f - p);
        if (g_lockPopOn[i]) {
            // Turning on: up fast, back gently - a sine hump shaped by an
            // ease-out - and the colour flashes toward white on the same
            // hump before settling on the accent.
            float hump = sinf(p * 3.14159265f);
            d = restD * (1.0f + (kLockPopScale - 1.0f) * hump * (1.0f - 0.35f * ease));
            color = MixColor(LockBulletColor(true), Color(255, 255, 255, 255), hump * 0.85f);
        } else {
            // Turning off: no size change, just the accent draining to the
            // idle grey.
            color = MixColor(LockBulletColor(true), LockBulletColor(false), ease);
        }
    }
    DrawLockBulletColored(g, cx, cy, d, color);
}

// Draws the section into the pill at [x, x+w) x [0, h).
static void PaintLockSection(Graphics& g, int x, int w, int h) {
    REAL runW = kLockBulletD * kLockCount + kLockBulletGap * (kLockCount - 1);
    REAL left = x + (w - runW) / 2.0f + kLockBulletD / 2.0f;
    REAL cy = h / 2.0f;
    for (int i = 0; i < kLockCount; i++)
        DrawLockKeyBullet(g, i, left + i * (kLockBulletD + kLockBulletGap), cy, kLockBulletD);
}

// The lock content of the shared flyout: the three keys side by side in a
// single compact line - bullet, name, state - at the shared panel width, so
// only the height differs from the other contents.
static const int kLockFlyoutW = kFlyoutW;
static const int kLockTileH = 36;
// The tiles run edge to edge across the panel, 8px outside the text padding
// like the hover plates of the list rows, so each has room for equal inner
// margins on both sides of "● Scroll 켜짐".
static const int kLockTileInset = kFlyoutPad - 8;
static const REAL kLockTilePad = 10.0f;    // inner margin, both sides
static int LockFlyoutW() { return kLockFlyoutW; }
static int LockFlyoutH() { return kFlyoutHeadH + kLockTileH + kFlyoutBottomPad; }
static REAL LockTileW() { return (REAL)(kLockFlyoutW - kLockTileInset * 2) / kLockCount; }

static void PaintLockRows(Graphics& g, int /*width*/) {
    const REAL tileW = LockTileW();
    const REAL top = (REAL)kFlyoutHeadH;
    for (int i = 0; i < kLockCount; i++) {
        REAL left = (REAL)kLockTileInset + i * tileW;
        if (i == g_aHoverRow && g_flyoutContent == FC_LOCK) {
            GraphicsPath hover;
            RoundedRectPath(hover, left + 1, top + 2, tileW - 2, (REAL)(kLockTileH - 4), 8.0f);
            SolidBrush hoverFill(Color(70, 255, 255, 255));
            g.FillPath(&hoverFill, &hover);
        }
        REAL textTop = top + (kLockTileH - 22) / 2.0f;
        DrawLockKeyBullet(g, i, left + kLockTilePad + 4.0f, top + kLockTileH / 2.0f, 8.0f);
        REAL textLeft = left + kLockTilePad + 13.0f;
        REAL textW = left + tileW - kLockTilePad - textLeft;
        DrawUiText(kLockNames[i], g_lockState[i] ? TS_STRONG : TS_BODY, TXA_LEFT, textLeft,
                   textTop, textW, 22, kInk);
        DrawUiText(g_lockState[i] ? L"켜짐" : L"꺼짐", TS_CAPTION, TXA_RIGHT, textLeft, textTop + 1,
                   textW, 22, kInkSoft);
    }
}

// Tile under a point in the flyout's own coordinates, -1 for none.
static int LockTileAt(int x, int y) {
    if (g_reveal < 0.999) return -1;
    if (y < kFlyoutHeadH || y >= kFlyoutHeadH + kLockTileH) return -1;
    int rel = x - kLockTileInset;
    if (rel < 0) return -1;
    int tile = (int)(rel / LockTileW());
    return tile < kLockCount ? tile : -1;
}

static void LockFlyoutMouseMove(int x, int y) {
    int tile = LockTileAt(x, y);
    if (tile != g_aHoverRow) {
        g_aHoverRow = tile;
        RenderFlyout(255);
    }
}

static void LockFlyoutClick(int x, int y) {
    int tile = LockTileAt(x, y);
    if (tile >= 0) ToggleLockKey(tile);
}

// ---- timers, on the pill's thread

static void LockInit(HWND pill) {
    if (!LockIslandActive()) return;
    ReadLockState(g_lockState);
    g_lockKnown = true;
    SetTimer(pill, IDT_LPOLL, 50, nullptr);
    FileLog(L"lock section state=%d%d%d", (int)g_lockState[0], (int)g_lockState[1],
            (int)g_lockState[2]);
}

static bool LockOnTimer(HWND hwnd, WPARAM id) {
    if (id == IDT_LPOLL) {
        bool next[kLockCount];
        for (int i = 0; i < kLockCount; i++) next[i] = g_lockState[i];
        if (ReadLockState(next) || !g_lockKnown) {
            bool popping = false;
            for (int i = 0; i < kLockCount; i++) {
                if (g_lockKnown && next[i] != g_lockState[i]) {
                    g_lockPop[i] = 0.0f;
                    g_lockPopOn[i] = next[i];
                    popping = true;
                }
                g_lockState[i] = next[i];
            }
            g_lockKnown = true;
            if (popping) SetTimer(hwnd, IDT_LPOP, 12, nullptr);
            RenderPill();
            if (g_reveal > 0.0 && g_flyoutContent == FC_LOCK) RenderFlyout(255);
        }
        return true;
    }
    if (id == IDT_LPOP) {
        bool any = false;
        for (int i = 0; i < kLockCount; i++) {
            if (g_lockPop[i] < 0.0f) continue;
            g_lockPop[i] += 0.07f;            // ~170ms, like the flyout swipe
            if (g_lockPop[i] >= 1.0f) g_lockPop[i] = -1.0f;
            else any = true;
        }
        if (!any) KillTimer(hwnd, IDT_LPOP);
        RenderPill();
        if (g_reveal > 0.0 && g_flyoutContent == FC_LOCK) RenderFlyout(255);
        return true;
    }
    return false;
}

static void IslandThread() {
    FileLog(L"island thread start");

    GdiplusStartupInput gdiplusInput;
    ULONG_PTR gdiplusToken;
    GdiplusStartup(&gdiplusToken, &gdiplusInput, nullptr);

    WNDCLASSW pillClass = {};
    pillClass.lpfnWndProc = PillWndProc;
    pillClass.hInstance = GetModuleHandleW(nullptr);
    pillClass.lpszClassName = L"BatteryIslandPill";
    pillClass.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    RegisterClassW(&pillClass);

    WNDCLASSW flyoutClass = {};
    flyoutClass.lpfnWndProc = FlyoutWndProc;
    flyoutClass.hInstance = GetModuleHandleW(nullptr);
    flyoutClass.lpszClassName = L"BatteryIslandFlyout";
    flyoutClass.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    RegisterClassW(&flyoutClass);

    // The media section's width comes from measured text, so it is set up
    // (and DirectWrite brought up) before the windows are sized from PillW().
    MediaInit(nullptr);
    g_pill = CreateBandedWindow(pillClass.lpszClassName, L"Battery Island",
                                PillLeft(), PillTop(),
                                PillW(), PillH());
    if (!g_pill) {
        FileLog(L"pill creation FAILED err=%lu", GetLastError());
        GdiplusShutdown(gdiplusToken);
        return;
    }
    // No SetLayeredWindowAttributes: presentation goes through UpdateLayeredWindow.
    ApplyWindowLook(g_pill);
    CreateBlurWindow(g_pillGlass, PillLeft(), PillTop(),
                     PillW(), PillH(), 16.0f);
    ShowWindow(g_pill, SW_SHOWNOACTIVATE);
    LayoutPillGlass();

    g_flyout = CreateBandedWindow(flyoutClass.lpszClassName, L"Battery Island Flyout",
                                  PillLeft(), PillTop() - kFlyoutGap - kFlyoutWinH,
                                  kFlyoutWinW, kFlyoutWinH);
    if (g_flyout) {
        CreateBlurWindow(g_flyoutGlass, PillLeft(),
                         PillTop() - kFlyoutGap - kFlyoutWinH,
                         kFlyoutWinW, kFlyoutWinH, 16.0f);
        HideBlurWindow(g_flyoutGlass);
        RenderFlyout(0);
        ApplyWindowLook(g_flyout);
    } else {
        FileLog(L"flyout creation FAILED err=%lu", GetLastError());
    }

    AudioInit(g_pill);
    LockInit(g_pill);
    RefreshDevices();
    RenderPill();
    SetTimer(g_pill, IDT_POLL, g_settings.pollSeconds * 1000, nullptr);
    // Checked often: a game going fullscreen must not leave the island on top.
    SetTimer(g_pill, IDT_FULLSCREEN, 250, nullptr);
    SyncGlowTimer(g_pill);
    FileLog(L"pill=%p flyout=%p at %d,%d", g_pill, g_flyout, PillLeft(), PillTop());

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0)) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    g_pill = nullptr;
    g_flyout = nullptr;
    UnregisterClassW(pillClass.lpszClassName, pillClass.hInstance);
    UnregisterClassW(flyoutClass.lpszClassName, flyoutClass.hInstance);
    ShutdownTextStack();
    GdiplusShutdown(gdiplusToken);
}

// ---------------------------------------------------------------- callbacks

static std::thread* g_islandThread = nullptr;

// Crash recorder: an access violation inside this DLL is logged with its RVA,
// the faulting data address and every return address on the stack that points
// into the DLL, so it can be resolved with the linker map (island.map). The
// exception is not handled - the process still dies as before.
static uintptr_t g_modBase = 0, g_modEnd = 0;
static LONG CALLBACK CrashRecorder(EXCEPTION_POINTERS* ep) {
    auto* rec = ep->ExceptionRecord;
    if (rec->ExceptionCode != EXCEPTION_ACCESS_VIOLATION) return EXCEPTION_CONTINUE_SEARCH;
    uintptr_t ip = (uintptr_t)rec->ExceptionAddress;
    uintptr_t rsp = (uintptr_t)ep->ContextRecord->Rsp;
    bool inModule = ip >= g_modBase && ip < g_modEnd;
    wchar_t frames[600] = L"";
    int found = 0;
    // Scan the stack even when the fault is outside the DLL (a call from our
    // code into a system DLL): the DLL's return addresses show who called.
    ULONG_PTR stackLow = 0, stackHigh = 0;
    GetCurrentThreadStackLimits(&stackLow, &stackHigh);
    for (int i = 0; i < 512 && found < 16; i++) {
        uintptr_t slot = rsp + (uintptr_t)i * sizeof(uintptr_t);
        if (slot < stackLow || slot + sizeof(uintptr_t) > stackHigh) break;
        uintptr_t v = *(uintptr_t*)slot;
        if (v >= g_modBase && v < g_modEnd) {
            wchar_t one[24];
            swprintf_s(one, L" %llx", (unsigned long long)(v - g_modBase));
            wcscat_s(frames, one);
            found++;
        }
    }
    if (!inModule && found == 0) return EXCEPTION_CONTINUE_SEARCH;
    HMODULE owner = nullptr;
    wchar_t ownerName[MAX_PATH] = L"?";
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           (LPCWSTR)ip, &owner) && owner)
        GetModuleFileNameW(owner, ownerName, MAX_PATH);
    FileLog(L"CRASH tid=%lu ip=%s+%llx %s addr=%llx | stack rvas:%s", GetCurrentThreadId(),
            wcsrchr(ownerName, L'\\') ? wcsrchr(ownerName, L'\\') + 1 : ownerName,
            (unsigned long long)(ip - (uintptr_t)owner),
            rec->ExceptionInformation[0] ? L"write" : L"read",
            (unsigned long long)rec->ExceptionInformation[1], frames);
    return EXCEPTION_CONTINUE_SEARCH;
}

// Input probe: the user reported that after quitting a fullscreen game
// nothing on screen took clicks for a while - and could not tell us while it
// happened. Every 200 ms this records who would get the mouse: the window
// under the cursor (and whether it is hung), the system-wide mouse capture,
// the foreground window and the cursor clip. Only CHANGES are logged, so it
// is quiet in normal use and dense exactly during an episode.
static std::atomic<bool> g_probeRunning{false};
static std::thread* g_probeThread = nullptr;

static void DescribeWindow(HWND h, wchar_t* out, size_t cap) {
    if (!h) { wcscpy_s(out, cap, L"-"); return; }
    wchar_t cls[64] = L"";
    GetClassNameW(h, cls, 64);
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    wchar_t exe[MAX_PATH] = L"?";
    if (HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)) {
        DWORD sz = MAX_PATH;
        QueryFullProcessImageNameW(p, 0, exe, &sz);
        CloseHandle(p);
    }
    const wchar_t* name = wcsrchr(exe, (wchar_t)92);
    RECT rc{};
    GetWindowRect(h, &rc);
    swprintf_s(out, cap, L"%s[%s:%lu]%s %d,%d-%d,%d", cls, name ? name + 1 : exe, pid,
               IsHungAppWindow(h) ? L" HUNG" : L"", rc.left, rc.top, rc.right, rc.bottom);
}

static void InputProbeThread() {
    std::wstring last;
    while (g_probeRunning) {
        Sleep(200);
        POINT pt{};
        GetCursorPos(&pt);
        HWND under = WindowFromPoint(pt);
        HWND root = under ? GetAncestor(under, GA_ROOT) : nullptr;
        GUITHREADINFO gti{};
        gti.cbSize = sizeof(gti);
        GetGUIThreadInfo(0, &gti);
        RECT clip{};
        GetClipCursor(&clip);
        wchar_t a[256], b[256], c[256];
        DescribeWindow(root, a, 256);
        DescribeWindow(gti.hwndCapture ? GetAncestor(gti.hwndCapture, GA_ROOT) : nullptr, b, 256);
        DescribeWindow(GetForegroundWindow(), c, 256);
        wchar_t line[900];
        swprintf_s(line, L"input: under=%s | capture=%s | fg=%s | clip=%d,%d-%d,%d", a, b, c, clip.left, clip.top,
                   clip.right, clip.bottom);
        // The cursor position is left out of the comparison: moving the
        // mouse over the same window is not a change worth a line.
        if (last != line) {
            last = line;
            FileLog(L"%s @%d,%d", line, pt.x, pt.y);
        }
    }
}

BOOL WhTool_ModInit() {
    FileLog(L"--- WhTool_ModInit");
    g_probeRunning = true;
    g_probeThread = new std::thread(InputProbeThread);
    {
        HMODULE self = nullptr;
        if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                               (LPCWSTR)&CrashRecorder, &self) && self) {
            auto* dos = (IMAGE_DOS_HEADER*)self;
            auto* nt = (IMAGE_NT_HEADERS*)((BYTE*)self + dos->e_lfanew);
            g_modBase = (uintptr_t)self;
            g_modEnd = g_modBase + nt->OptionalHeader.SizeOfImage;
            AddVectoredExceptionHandler(1, CrashRecorder);
        }
    }
    LoadSettings();
    g_running = true;
    g_islandThread = new std::thread(IslandThread);
    return TRUE;
}

// Settings can move the islands (dock <-> free, new coordinates, new size):
// both pills follow, and the flyout - anchored to the old spot - is dropped.
static void RepositionIslands() {
    if (!g_pill) return;
    KillTimer(g_pill, IDT_REVEAL);
    KillTimer(g_pill, IDT_FADE);
    KillTimer(g_pill, IDT_LINGER);
    g_reveal = 0.0;
    g_revealTarget = false;
    g_swiping = false;
    ApplyReveal();

    SetWindowPos(g_pill, nullptr, PillLeft(), PillTop(), PillW(), PillH(),
                 SWP_NOZORDER | SWP_NOACTIVATE);
    LayoutPillGlass();
    RenderPill();
    PinAboveTaskbar();
    FileLog(L"repositioned: pill %d,%d w=%d", PillLeft(), PillTop(), PillW());
}

// Called on the Windhawk engine thread. Reloading here rewrote the settings
// strings and drove GDI+/D2D/window calls while the UI thread was using the
// same objects - a race that can corrupt the heap (c0000374). The work is
// handed to the island's own thread instead.
void WhTool_ModSettingsChanged() {
    if (g_pill && IsWindow(g_pill)) PostMessageW(g_pill, APP_WM_SETTINGS, 0, 0);
    else LoadSettings();
}

void WhTool_ModUninit() {
    g_running = false;
    g_probeRunning = false;
    if (g_probeThread) {
        if (g_probeThread->joinable()) g_probeThread->join();
        delete g_probeThread;
        g_probeThread = nullptr;
    }

    // Post, never send: the engine thread must not block on a wedged UI thread.
    if (g_pill && IsWindow(g_pill)) PostMessageW(g_pill, APP_WM_CLOSE, 0, 0);

    if (g_islandThread) {
        // Join with a deadline. An unbounded join was why a stuck UI thread
        // left the tool-mod host process alive forever: the boilerplate never
        // reached its ExitProcess, so the old build stayed loaded and every
        // rebuilt DLL was ignored until a reboot.
        HANDLE handle = (HANDLE)g_islandThread->native_handle();
        if (WaitForSingleObject(handle, 6000) == WAIT_OBJECT_0) {
            g_islandThread->join();
        } else {
            FileLog(L"island thread did not exit in time; detaching");
            g_islandThread->detach();
        }
        delete g_islandThread;
        g_islandThread = nullptr;
    }
}
bool g_isToolModProcessLauncher;
HANDLE g_toolModProcessMutex;

void WINAPI EntryPoint_Hook() {
    Wh_Log(L">");
    ExitThread(0);
}

BOOL Wh_ModInit() {
    bool isService = false;
    bool isToolModProcess = false;
    bool isCurrentToolModProcess = false;
    int argc;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLine(), &argc);
    if (!argv) {
        Wh_Log(L"CommandLineToArgvW failed");
        return FALSE;
    }

    for (int i = 1; i < argc; i++) {
        if (wcscmp(argv[i], L"-service") == 0) {
            isService = true;
            break;
        }
    }

    for (int i = 1; i < argc - 1; i++) {
        if (wcscmp(argv[i], L"-tool-mod") == 0) {
            isToolModProcess = true;
            if (wcscmp(argv[i + 1], WH_MOD_ID) == 0) {
                isCurrentToolModProcess = true;
            }
            break;
        }
    }

    LocalFree(argv);

    if (isService) {
        return FALSE;
    }

    if (isCurrentToolModProcess) {
        g_toolModProcessMutex =
            CreateMutex(nullptr, TRUE, L"windhawk-tool-mod_" WH_MOD_ID);
        if (!g_toolModProcessMutex) {
            Wh_Log(L"CreateMutex failed");
            ExitProcess(1);
        }

        if (GetLastError() == ERROR_ALREADY_EXISTS) {
            Wh_Log(L"Tool mod already running (%s)", WH_MOD_ID);
            ExitProcess(1);
        }

        if (!WhTool_ModInit()) {
            ExitProcess(1);
        }

        IMAGE_DOS_HEADER* dosHeader =
            (IMAGE_DOS_HEADER*)GetModuleHandle(nullptr);
        IMAGE_NT_HEADERS* ntHeaders =
            (IMAGE_NT_HEADERS*)((BYTE*)dosHeader + dosHeader->e_lfanew);

        DWORD entryPointRVA = ntHeaders->OptionalHeader.AddressOfEntryPoint;
        void* entryPoint = (BYTE*)dosHeader + entryPointRVA;

        Wh_SetFunctionHook(entryPoint, (void*)EntryPoint_Hook, nullptr);
        return TRUE;
    }

    if (isToolModProcess) {
        return FALSE;
    }

    g_isToolModProcessLauncher = true;
    return TRUE;
}

void Wh_ModAfterInit() {
    if (!g_isToolModProcessLauncher) {
        return;
    }

    WCHAR currentProcessPath[MAX_PATH];
    switch (GetModuleFileName(nullptr, currentProcessPath,
                              ARRAYSIZE(currentProcessPath))) {
        case 0:
        case ARRAYSIZE(currentProcessPath):
            Wh_Log(L"GetModuleFileName failed");
            return;
    }

    WCHAR
    commandLine[MAX_PATH + 2 +
                (sizeof(L" -tool-mod \"" WH_MOD_ID "\"") / sizeof(WCHAR)) - 1];
    swprintf_s(commandLine, L"\"%s\" -tool-mod \"%s\"", currentProcessPath,
               WH_MOD_ID);

    HMODULE kernelModule = GetModuleHandle(L"kernelbase.dll");
    if (!kernelModule) {
        kernelModule = GetModuleHandle(L"kernel32.dll");
        if (!kernelModule) {
            Wh_Log(L"No kernelbase.dll/kernel32.dll");
            return;
        }
    }

    using CreateProcessInternalW_t = BOOL(WINAPI*)(
        HANDLE hUserToken, LPCWSTR lpApplicationName, LPWSTR lpCommandLine,
        LPSECURITY_ATTRIBUTES lpProcessAttributes,
        LPSECURITY_ATTRIBUTES lpThreadAttributes, WINBOOL bInheritHandles,
        DWORD dwCreationFlags, LPVOID lpEnvironment, LPCWSTR lpCurrentDirectory,
        LPSTARTUPINFOW lpStartupInfo,
        LPPROCESS_INFORMATION lpProcessInformation,
        PHANDLE hRestrictedUserToken);
    CreateProcessInternalW_t pCreateProcessInternalW =
        (CreateProcessInternalW_t)GetProcAddress(kernelModule,
                                                 "CreateProcessInternalW");
    if (!pCreateProcessInternalW) {
        Wh_Log(L"No CreateProcessInternalW");
        return;
    }

    STARTUPINFO si{
        .cb = sizeof(STARTUPINFO),
        .dwFlags = STARTF_FORCEOFFFEEDBACK,
    };
    PROCESS_INFORMATION pi;
    if (!pCreateProcessInternalW(nullptr, currentProcessPath, commandLine,
                                 nullptr, nullptr, FALSE, NORMAL_PRIORITY_CLASS,
                                 nullptr, nullptr, &si, &pi, nullptr)) {
        Wh_Log(L"CreateProcess failed");
        return;
    }

    CloseHandle(pi.hProcess);
    CloseHandle(pi.hThread);
}

void Wh_ModSettingsChanged() {
    if (g_isToolModProcessLauncher) {
        return;
    }

    WhTool_ModSettingsChanged();
}

void Wh_ModUninit() {
    if (g_isToolModProcessLauncher) {
        return;
    }

    WhTool_ModUninit();
    ExitProcess(0);
}
