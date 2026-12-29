// StartHookHost.exe: runs the Start hook in an elevated process.
//
// Windows doesn't deliver input to a normal process's low-level hooks while an elevated
// (administrator) window has focus, so the Windows key would open the system Start menu over
// admin terminals. The installer can register a scheduled task that starts this host with highest
// privileges; Doorstep.exe runs the task at startup. The menu itself stays unelevated, so
// apps it launches never inherit administrator rights.
//
// Protocol (all PostMessage):
//   host -> UI  WM_HOST_HELLO      wParam = host window, lParam = host process id
//   host -> UI  WM_STARTHOOK       hook events, forwarded unchanged
//   UI -> host  WM_HOST_TRIGGERS   wParam = StartHookTrigger mask
//   UI -> host  WM_HOST_QUIT
// The host exits when the UI's window goes away.

#include <windows.h>

#include "../StartHook/StartHook.h"

namespace
{
constexpr UINT WM_STARTHOOK = WM_APP + 0x57;  // Same value the UI's HookBridge listens for.
constexpr UINT WM_HOST_HELLO = WM_APP + 0x59;
constexpr UINT WM_HOST_TRIGGERS = WM_APP + 0x60;
constexpr UINT WM_HOST_QUIT = WM_APP + 0x61;
constexpr UINT_PTR kWatchTimer = 1;
constexpr WORD kMaskVk = 0xE8;

HWND g_ui = nullptr;
DWORD g_uiPid = 0;

// The UI must be able to take the foreground from an elevated window. Injected input makes this
// process the one that "received the last input", which lets it pass that right on.
void GrantForeground()
{
    INPUT in[2]{};
    in[0].type = in[1].type = INPUT_KEYBOARD;
    in[0].ki.wVk = in[1].ki.wVk = kMaskVk;
    in[1].ki.dwFlags = KEYEVENTF_KEYUP;
    in[0].ki.dwExtraInfo = in[1].ki.dwExtraInfo = STARTHOOK_INJECT_MARKER;
    SendInput(2, in, sizeof(INPUT));
    AllowSetForegroundWindow(g_uiPid);
}

LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    switch (msg)
    {
    case WM_STARTHOOK:
        if (static_cast<int>(wParam) != StartHookEvent_ButtonsChanged)
            GrantForeground();
        PostMessageW(g_ui, WM_STARTHOOK, wParam, lParam);
        return 0;
    case WM_HOST_TRIGGERS:
        StartHook_SetTriggers(static_cast<int>(wParam));
        return 0;
    case WM_HOST_QUIT:
        DestroyWindow(hwnd);
        return 0;
    case WM_TIMER:
        if (wParam == kWatchTimer && !IsWindow(g_ui))
            DestroyWindow(hwnd);
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}
}  // namespace

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int)
{
    HANDLE mutex = CreateMutexW(nullptr, TRUE, L"Local\\Doorstep.HookHost");
    if (!mutex || GetLastError() == ERROR_ALREADY_EXISTS)
        return 0;

    g_ui = FindWindowExW(HWND_MESSAGE, nullptr, L"Doorstep.HookBridge", nullptr);
    if (!g_ui || !GetWindowThreadProcessId(g_ui, &g_uiPid))
        return 1;  // The menu isn't running; it starts us, so there's nothing to do.

    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = instance;
    wc.lpszClassName = L"Doorstep.HookHost";
    if (!RegisterClassExW(&wc))
        return 2;
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, wc.lpszClassName, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr,
                                instance, nullptr);
    if (!hwnd)
        return 3;

    // Let the unelevated UI talk to us.
    ChangeWindowMessageFilterEx(hwnd, WM_HOST_TRIGGERS, MSGFLT_ALLOW, nullptr);
    ChangeWindowMessageFilterEx(hwnd, WM_HOST_QUIT, MSGFLT_ALLOW, nullptr);

    if (FAILED(StartHook_Install(hwnd, WM_STARTHOOK)))
        return 4;
    SetTimer(hwnd, kWatchTimer, 2000, nullptr);
    PostMessageW(g_ui, WM_HOST_HELLO, reinterpret_cast<WPARAM>(hwnd), static_cast<LPARAM>(GetCurrentProcessId()));

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0)
        DispatchMessageW(&msg);

    StartHook_Uninstall();
    ReleaseMutex(mutex);
    CloseHandle(mutex);
    return 0;
}
