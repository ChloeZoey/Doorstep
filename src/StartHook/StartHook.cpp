// StartHook: low-level input interception for the Doorstep Start menu replacement.
//
// Design rules:
//  * The hook callbacks run on a dedicated native thread that does nothing else. Windows silently
//    removes low-level hooks that take longer than LowLevelHooksTimeout (~300ms on 11), so nothing
//    that can block (UIA, COM, managed code, GC) ever runs on that thread.
//  * Events reach the app via PostMessage (never SendMessage) so the hook never waits on the UI.
//  * Start button locations come from UI Automation on a separate background thread and are read by
//    the mouse hook under a shared SRW lock (cheap, uncontended).

#include "StartHook.h"

#include <ole2.h>  // WIN32_LEAN_AND_MEAN drops the COM headers UIAutomation.h relies on.
#include <UIAutomation.h>
#include <atomic>
#include <vector>

namespace
{
constexpr WORD kMaskVk = 0xE8;  // Unassigned virtual key; used to "disguise" a lone Win release.
constexpr DWORD kUiaRefreshMs = 5000;
constexpr ULONGLONG kHoverRefreshMs = 400;  // At most one re-locate per this while over a taskbar.
constexpr DWORD kEscRepeatMs = 1200;        // Longer than any keyboard repeat delay.

HWND g_target = nullptr;
UINT g_message = 0;

HANDLE g_hookThread = nullptr;
DWORD g_hookThreadId = 0;
HANDLE g_hookReady = nullptr;
HRESULT g_hookResult = S_OK;

HANDLE g_uiaThread = nullptr;
HANDLE g_uiaStop = nullptr;
HANDLE g_uiaRefresh = nullptr;

std::atomic<bool> g_enabled{true};
std::atomic<int> g_triggers{StartHookTrigger_All};
std::atomic<int> g_uiaStage{0};      // Diagnostics: how far the UIA thread got.
std::atomic<HRESULT> g_uiaHr{S_OK};  // Diagnostics: last failing HRESULT on the UIA thread.
std::atomic<int> g_uiaScans{0};
std::atomic<LONGLONG> g_lastEventQpc{0};

// A Start button and the taskbar it sits on, both as they were at the last scan.
struct StartButton
{
    HWND taskbar;
    RECT taskbarRect;
    RECT rect;
};

SRWLOCK g_rectLock = SRWLOCK_INIT;
std::vector<StartButton> g_startButtons;  // Guarded by g_rectLock.

// Hook-thread-only state.
bool g_winDown = false;
bool g_winCombo = false;
bool g_swallowLeftUp = false;
bool g_swallowEscUp = false;
DWORD g_lastEscDown = 0;
ULONGLONG g_lastHoverRefresh = 0;

HMODULE ThisModule()
{
    HMODULE module = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&ThisModule), &module);
    return module;
}

void PostEvent(StartHookEvent evt, LPARAM lParam = 0)
{
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    g_lastEventQpc.store(now.QuadPart, std::memory_order_relaxed);
    PostMessageW(g_target, g_message, static_cast<WPARAM>(evt), lParam);
}

bool IsKeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

bool TriggerOn(int trigger) { return (g_triggers.load(std::memory_order_relaxed) & trigger) != 0; }

// Whether a Win key is really still held. Its release is missed when the lock screen or an
// administrator window has the input by then (Win+L, or Win+1 to such a window), and the next
// press would otherwise pass for auto-repeat of the old one.
bool WinHeld()
{
    if (g_winDown && !IsKeyDown(VK_LWIN) && !IsKeyDown(VK_RWIN))
        g_winDown = g_winCombo = false;
    return g_winDown;
}

bool HitStartButton(POINT pt)
{
    HWND taskbar = nullptr;
    AcquireSRWLockShared(&g_rectLock);
    for (const StartButton& b : g_startButtons)
    {
        // An auto-hidden taskbar slides, taking the button along.
        RECT now{};
        if (!GetWindowRect(b.taskbar, &now))
            continue;
        RECT r = b.rect;
        OffsetRect(&r, now.left - b.taskbarRect.left, now.top - b.taskbarRect.top);
        if (PtInRect(&r, pt))
        {
            taskbar = b.taskbar;
            break;
        }
    }
    ReleaseSRWLockShared(&g_rectLock);
    // Something may cover the taskbar there: a full-screen browser, game or remote desktop.
    return taskbar && GetAncestor(WindowFromPoint(pt), GA_ROOT) == taskbar;
}

// Opening or closing an app moves the Start button of a centered taskbar. The pointer has to cross
// the taskbar to reach it, so look again then instead of trusting a rect that's seconds old.
void RefreshOnHover(POINT pt)
{
    bool over = false;
    AcquireSRWLockShared(&g_rectLock);
    for (const StartButton& b : g_startButtons)
        over = over || PtInRect(&b.taskbarRect, pt);
    ReleaseSRWLockShared(&g_rectLock);
    if (!over)
        return;
    const ULONGLONG now = GetTickCount64();
    if (now - g_lastHoverRefresh < kHoverRefreshMs)
        return;
    g_lastHoverRefresh = now;
    SetEvent(g_uiaRefresh);
}

KEYBDINPUT MakeKey(WORD vk, DWORD flags)
{
    KEYBDINPUT k{};
    k.wVk = vk;
    k.dwFlags = flags;
    k.dwExtraInfo = STARTHOOK_INJECT_MARKER;
    return k;
}

LRESULT CALLBACK KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
{
    if (code != HC_ACTION || !g_enabled.load(std::memory_order_relaxed))
        return CallNextHookEx(nullptr, code, wParam, lParam);

    const auto* k = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lParam);
    if (k->dwExtraInfo == STARTHOOK_INJECT_MARKER)
        return CallNextHookEx(nullptr, code, wParam, lParam);

    const bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
    const bool isWin = k->vkCode == VK_LWIN || k->vkCode == VK_RWIN;

    if (isWin)
    {
        if (down)
        {
            if (!WinHeld())  // Ignore auto-repeat.
            {
                g_winDown = true;
                // Ctrl/Alt/Shift already held: it's a chord, leave it to the system.
                g_winCombo = IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU) || IsKeyDown(VK_SHIFT);
            }
            return CallNextHookEx(nullptr, code, wParam, lParam);
        }

        const bool lone = g_winDown && !g_winCombo;
        g_winDown = false;
        if (!lone || !TriggerOn(StartHookTrigger_WinKey))
            return CallNextHookEx(nullptr, code, wParam, lParam);

        // Lone Win press. Swallow the real release and replay it after a dummy key so the shell
        // sees "Win + something" and does not open the system Start menu. Win down already went
        // through, so Win+X style shortcuts are untouched.
        INPUT in[3]{};
        in[0].type = in[1].type = in[2].type = INPUT_KEYBOARD;
        in[0].ki = MakeKey(kMaskVk, 0);
        in[1].ki = MakeKey(kMaskVk, KEYEVENTF_KEYUP);
        in[2].ki = MakeKey(static_cast<WORD>(k->vkCode), KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY);
        if (SendInput(3, in, sizeof(INPUT)) != 3)
            return CallNextHookEx(nullptr, code, wParam, lParam);  // Never leave Win stuck down.

        PostEvent(StartHookEvent_WinKey);
        return 1;
    }

    if (down && g_winDown)
        g_winCombo = true;

    if (k->vkCode == VK_ESCAPE)
    {
        if (down && TriggerOn(StartHookTrigger_CtrlEsc) && IsKeyDown(VK_CONTROL) && !IsKeyDown(VK_MENU) &&
            !IsKeyDown(VK_SHIFT) && !WinHeld())
        {
            // Holding the keys repeats Esc: open or close once, not over and over.
            const bool repeat = g_swallowEscUp && k->time - g_lastEscDown < kEscRepeatMs;
            g_swallowEscUp = true;
            g_lastEscDown = k->time;
            if (!repeat)
                PostEvent(StartHookEvent_CtrlEsc);
            return 1;
        }
        if (!down && g_swallowEscUp)
        {
            g_swallowEscUp = false;
            return 1;
        }
    }

    return CallNextHookEx(nullptr, code, wParam, lParam);
}

LRESULT CALLBACK MouseProc(int code, WPARAM wParam, LPARAM lParam)
{
    if (code != HC_ACTION || !g_enabled.load(std::memory_order_relaxed))
        return CallNextHookEx(nullptr, code, wParam, lParam);

    const auto* m = reinterpret_cast<const MSLLHOOKSTRUCT*>(lParam);
    if (m->dwExtraInfo == STARTHOOK_INJECT_MARKER)
        return CallNextHookEx(nullptr, code, wParam, lParam);

    switch (wParam)
    {
    case WM_MOUSEMOVE:
        if (TriggerOn(StartHookTrigger_StartButton))
            RefreshOnHover(m->pt);
        break;
    case WM_LBUTTONDOWN:
        g_swallowLeftUp = false;  // Its release was missed if a UAC or lock screen came up between.
        if (WinHeld())
        {
            g_winCombo = true;
            break;
        }
        if (TriggerOn(StartHookTrigger_StartButton) && HitStartButton(m->pt))
        {
            g_swallowLeftUp = true;
            PostEvent(StartHookEvent_StartButton, MAKELPARAM(static_cast<short>(m->pt.x), static_cast<short>(m->pt.y)));
            return 1;
        }
        break;
    case WM_LBUTTONUP:
        if (g_swallowLeftUp)
        {
            g_swallowLeftUp = false;
            return 1;
        }
        break;
    case WM_RBUTTONDOWN:
    case WM_MBUTTONDOWN:
    case WM_XBUTTONDOWN:
    case WM_MOUSEWHEEL:
    case WM_MOUSEHWHEEL:
        if (g_winDown)
            g_winCombo = true;
        break;
    default:
        break;
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

DWORD WINAPI HookThreadProc(LPVOID)
{
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);

    MSG msg;
    PeekMessageW(&msg, nullptr, WM_USER, WM_USER, PM_NOREMOVE);  // Create the message queue.

    HMODULE module = ThisModule();
    HHOOK kb = SetWindowsHookExW(WH_KEYBOARD_LL, KeyboardProc, module, 0);
    HHOOK ms = kb ? SetWindowsHookExW(WH_MOUSE_LL, MouseProc, module, 0) : nullptr;
    if (!kb || !ms)
    {
        g_hookResult = HRESULT_FROM_WIN32(GetLastError());
        if (kb)
            UnhookWindowsHookEx(kb);
        SetEvent(g_hookReady);
        return 1;
    }
    g_hookResult = S_OK;
    SetEvent(g_hookReady);

    while (GetMessageW(&msg, nullptr, 0, 0) > 0)
    {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    UnhookWindowsHookEx(ms);
    UnhookWindowsHookEx(kb);
    return 0;
}

// Note: on recent Windows 11 builds EnumWindows does not return the taskbar windows (they live in
// a separate z-order band), but FindWindowEx still does.
std::vector<HWND> FindTaskbars()
{
    std::vector<HWND> windows;
    for (const wchar_t* cls : {L"Shell_TrayWnd", L"Shell_SecondaryTrayWnd"})
    {
        HWND hwnd = nullptr;
        while ((hwnd = FindWindowExW(nullptr, hwnd, cls, nullptr)) != nullptr)
            windows.push_back(hwnd);
    }
    return windows;
}

void LocateStartButtons(IUIAutomation* uia, IUIAutomationCondition* condition)
{
    const std::vector<HWND> taskbars = FindTaskbars();
    g_uiaStage = 10 + static_cast<int>(taskbars.size());

    std::vector<StartButton> buttons;
    for (HWND hwnd : taskbars)
    {
        IUIAutomationElement* root = nullptr;
        HRESULT hr = uia->ElementFromHandle(hwnd, &root);
        if (FAILED(hr) || !root)
        {
            g_uiaHr = hr;
            continue;
        }
        IUIAutomationElement* button = nullptr;
        hr = root->FindFirst(TreeScope_Descendants, condition, &button);
        if (FAILED(hr))
            g_uiaHr = hr;
        if (SUCCEEDED(hr) && button)
        {
            StartButton b{hwnd, {}, {}};
            if (SUCCEEDED(button->get_CurrentBoundingRectangle(&b.rect)) && b.rect.right > b.rect.left &&
                b.rect.bottom > b.rect.top && GetWindowRect(hwnd, &b.taskbarRect))
                buttons.push_back(b);
            button->Release();
        }
        root->Release();
    }

    bool changed;
    AcquireSRWLockExclusive(&g_rectLock);
    changed = buttons.size() != g_startButtons.size();
    for (size_t i = 0; !changed && i < buttons.size(); ++i)
        changed = buttons[i].taskbar != g_startButtons[i].taskbar ||
                  !EqualRect(&buttons[i].taskbarRect, &g_startButtons[i].taskbarRect) ||
                  !EqualRect(&buttons[i].rect, &g_startButtons[i].rect);
    if (changed)
        g_startButtons.swap(buttons);
    const int count = static_cast<int>(g_startButtons.size());
    ReleaseSRWLockExclusive(&g_rectLock);

    g_uiaScans.fetch_add(1);
    if (changed)
        PostMessageW(g_target, g_message, StartHookEvent_ButtonsChanged, count);
}

DWORD WINAPI UiaThreadProc(LPVOID)
{
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
    g_uiaStage = 1;
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hr))
    {
        g_uiaHr = hr;
        return 1;
    }

    g_uiaStage = 2;
    IUIAutomation* uia = nullptr;
    IUIAutomationCondition* condition = nullptr;
    hr = CoCreateInstance(__uuidof(CUIAutomation), nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&uia));
    if (FAILED(hr))
        g_uiaHr = hr;
    else
    {
        g_uiaStage = 3;
        VARIANT id;
        VariantInit(&id);
        id.vt = VT_BSTR;
        id.bstrVal = SysAllocString(L"StartButton");
        uia->CreatePropertyCondition(UIA_AutomationIdPropertyId, id, &condition);
        VariantClear(&id);
    }

    if (uia && condition)
    {
        HANDLE waits[2] = {g_uiaStop, g_uiaRefresh};
        DWORD wait;
        do
        {
            LocateStartButtons(uia, condition);
            wait = WaitForMultipleObjects(2, waits, FALSE, kUiaRefreshMs);
        } while (wait == WAIT_TIMEOUT || wait == WAIT_OBJECT_0 + 1);
    }

    if (condition)
        condition->Release();
    if (uia)
        uia->Release();
    CoUninitialize();
    return 0;
}

void CloseHandleSafe(HANDLE& h)
{
    if (h)
    {
        CloseHandle(h);
        h = nullptr;
    }
}
}  // namespace

STARTHOOK_API HRESULT __stdcall StartHook_Install(HWND target, UINT message)
{
    if (g_hookThread)
        return HRESULT_FROM_WIN32(ERROR_ALREADY_INITIALIZED);
    if (!IsWindow(target))
        return E_INVALIDARG;

    g_target = target;
    g_message = message;
    g_enabled = true;
    g_winDown = g_winCombo = g_swallowLeftUp = g_swallowEscUp = false;
    // Made before the hook thread, which signals the refresh event.
    g_uiaStop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_uiaRefresh = CreateEventW(nullptr, FALSE, FALSE, nullptr);

    g_hookReady = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_hookThread = CreateThread(nullptr, 0, HookThreadProc, nullptr, 0, &g_hookThreadId);
    if (!g_hookThread)
    {
        const HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
        CloseHandleSafe(g_hookReady);
        CloseHandleSafe(g_uiaStop);
        CloseHandleSafe(g_uiaRefresh);
        return hr;
    }
    WaitForSingleObject(g_hookReady, INFINITE);
    CloseHandleSafe(g_hookReady);
    if (FAILED(g_hookResult))
    {
        WaitForSingleObject(g_hookThread, INFINITE);
        CloseHandleSafe(g_hookThread);
        CloseHandleSafe(g_uiaStop);
        CloseHandleSafe(g_uiaRefresh);
        return g_hookResult;
    }

    g_uiaThread = CreateThread(nullptr, 0, UiaThreadProc, nullptr, 0, nullptr);
    return S_OK;
}

STARTHOOK_API void __stdcall StartHook_Uninstall()
{
    if (g_hookThread)
    {
        PostThreadMessageW(g_hookThreadId, WM_QUIT, 0, 0);
        WaitForSingleObject(g_hookThread, 2000);
        CloseHandleSafe(g_hookThread);
    }
    if (g_uiaThread)
    {
        SetEvent(g_uiaStop);
        const bool exited = WaitForSingleObject(g_uiaThread, 2000) == WAIT_OBJECT_0;
        CloseHandleSafe(g_uiaThread);
        if (!exited)
        {
            // Still inside a call to a busy Explorer, and it waits on these when that returns, so
            // leave them open for it. A later install makes its own.
            g_uiaStop = g_uiaRefresh = nullptr;
            return;
        }
    }
    CloseHandleSafe(g_uiaStop);
    CloseHandleSafe(g_uiaRefresh);
}

STARTHOOK_API void __stdcall StartHook_SetEnabled(BOOL enabled) { g_enabled = enabled != FALSE; }

STARTHOOK_API void __stdcall StartHook_SetTriggers(int triggers) { g_triggers = triggers & StartHookTrigger_All; }

STARTHOOK_API void __stdcall StartHook_RefreshStartButtons()
{
    if (g_uiaRefresh)
        SetEvent(g_uiaRefresh);
}

STARTHOOK_API LONGLONG __stdcall StartHook_LastEventTimestamp() { return g_lastEventQpc.load(); }

STARTHOOK_API void __stdcall StartHook_GetDiagnostics(int* uiaStage, HRESULT* uiaHr, int* uiaScans)
{
    if (uiaStage)
        *uiaStage = g_uiaStage.load();
    if (uiaHr)
        *uiaHr = g_uiaHr.load();
    if (uiaScans)
        *uiaScans = g_uiaScans.load();
}

STARTHOOK_API BOOL __stdcall StartHook_HitTest(int x, int y) { return HitStartButton(POINT{x, y}); }

STARTHOOK_API int __stdcall StartHook_GetStartButtons(RECT* rects, int maxCount)
{
    AcquireSRWLockShared(&g_rectLock);
    const int count = static_cast<int>(g_startButtons.size());
    for (int i = 0; i < count && i < maxCount && rects; ++i)
        rects[i] = g_startButtons[i].rect;
    ReleaseSRWLockShared(&g_rectLock);
    return count;
}
