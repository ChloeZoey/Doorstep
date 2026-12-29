#pragma once
#include <windows.h>

#ifdef STARTHOOK_EXPORTS
#define STARTHOOK_API extern "C" __declspec(dllexport)
#else
#define STARTHOOK_API extern "C" __declspec(dllimport)
#endif

// Event codes posted to the target window as wParam of the registered message.
enum StartHookEvent : int
{
    StartHookEvent_WinKey = 1,          // Lone Win key press+release. lParam = 0.
    StartHookEvent_StartButton = 2,     // Left click on a taskbar Start button. lParam = MAKELPARAM(x, y) (physical px).
    StartHookEvent_CtrlEsc = 3,         // Ctrl+Esc. lParam = 0.
    StartHookEvent_ButtonsChanged = 4,  // Start button rects were refreshed. lParam = number of buttons found.
};

// Installs low-level keyboard/mouse hooks on a dedicated high-priority native thread and starts a
// background thread that locates taskbar Start buttons via UI Automation.
// Events are delivered with PostMessage(target, message, StartHookEvent, lParam).
// Returns S_OK, or an HRESULT on failure.
STARTHOOK_API HRESULT __stdcall StartHook_Install(HWND target, UINT message);

STARTHOOK_API void __stdcall StartHook_Uninstall();

// Temporarily stop intercepting (e.g. while a settings dialog wants the real Start menu).
STARTHOOK_API void __stdcall StartHook_SetEnabled(BOOL enabled);

// Which inputs open the menu. A disabled trigger passes through to Windows untouched, so the
// system Start menu still opens for it.
enum StartHookTrigger : int
{
    StartHookTrigger_WinKey = 1,
    StartHookTrigger_StartButton = 2,
    StartHookTrigger_CtrlEsc = 4,
    StartHookTrigger_All = 7,
};
STARTHOOK_API void __stdcall StartHook_SetTriggers(int triggers);

// Ask the UIA thread to re-locate Start buttons now (taskbar moved, DPI change, ...).
STARTHOOK_API void __stdcall StartHook_RefreshStartButtons();

// QueryPerformanceCounter value at the moment the most recent event was detected in the hook.
STARTHOOK_API LONGLONG __stdcall StartHook_LastEventTimestamp();

// Copies up to maxCount Start button rects (physical screen px). Returns the total number known.
STARTHOOK_API int __stdcall StartHook_GetStartButtons(RECT* rects, int maxCount);

// Whether a click at this screen point (physical px) would land on a Start button. Diagnostics.
STARTHOOK_API BOOL __stdcall StartHook_HitTest(int x, int y);

// Diagnostics for the Start button locator thread.
STARTHOOK_API void __stdcall StartHook_GetDiagnostics(int* uiaStage, HRESULT* uiaHr, int* uiaScans);

// ---------------------------------------------------------------------------------------------
// App index (shell:AppsFolder): Win32 shortcuts and packaged apps, the same set the system Start
// menu shows.
// ---------------------------------------------------------------------------------------------

struct StartAppInfo
{
    const wchar_t* name;         // Display name.
    const wchar_t* parsingName;  // Launch with shell:AppsFolder\<parsingName>. Unique per app.
    const wchar_t* aumid;        // AppUserModelID, or null.
    const wchar_t* targetPath;   // Shortcut target for Win32 apps, or null.
    const wchar_t* iconPath;     // Cached PNG, or null if the icon could not be extracted.
};

typedef void(__stdcall* StartAppCallback)(const StartAppInfo* info, void* context);

// Enumerates every app synchronously (on an internal STA thread), invoking callback once per app
// from that thread. Icons are written to iconCacheDir as PNGs of iconSize px; existing files are
// reused unless refreshIcons is set.
STARTHOOK_API HRESULT __stdcall StartApps_Enumerate(const wchar_t* iconCacheDir, int iconSize, BOOL refreshIcons,
                                                    StartAppCallback callback, void* context);

// Launches an app (verb null = default, L"runas" = as administrator) on a background STA thread,
// so UAC or slow shell handlers never block the caller. Returns immediately.
STARTHOOK_API HRESULT __stdcall StartApps_Invoke(const wchar_t* parsingName, const wchar_t* verb);

// Whether the PC can sleep at all: S1 to S3, or Modern Standby.
STARTHOOK_API BOOL __stdcall StartPower_CanSleep();

// ShellExecuteEx on a background STA thread: opens a file, folder, URL or command. verb null =
// default, L"runas" = as administrator. Environment variables in file are expanded.
STARTHOOK_API HRESULT __stdcall StartShell_Execute(const wchar_t* file, const wchar_t* parameters, const wchar_t* verb,
                                                   const wchar_t* directory);

// Opens File Explorer with the given file selected.
STARTHOOK_API HRESULT __stdcall StartApps_ShowInFolder(const wchar_t* path);

// Writes a shortcut (.lnk) to the app's shell:AppsFolder item, like the one Windows makes when an
// app is dragged out of its own Start menu. Synchronous.
STARTHOOK_API HRESULT __stdcall StartApps_CreateShortcut(const wchar_t* parsingName, const wchar_t* linkPath);

// ---------------------------------------------------------------------------------------------
// Files: Windows Search queries, recent files, jump lists and file icons. All calls are
// synchronous; call them from one background STA thread.
// ---------------------------------------------------------------------------------------------

struct StartFileInfo
{
    const wchar_t* path;  // File system path.
    const wchar_t* name;  // Display name.
    BOOL isFolder;
    LONGLONG time;        // FILETIME (UTC) as an integer: modified time, or when it was last opened. 0 = unknown.
};

typedef void(__stdcall* StartFileCallback)(const StartFileInfo* info, void* context);

// Searches the Windows Search index for files and folders whose names contain every word of
// query (word-prefix match), most recently modified first. Returns S_FALSE if the query has no
// searchable words, or an HRESULT if the index is unavailable.
STARTHOOK_API HRESULT __stdcall StartFiles_Search(const wchar_t* query, int maxResults, StartFileCallback callback,
                                                  void* context);

// The user's recently opened files (the Recent Items folder), newest first. Folders and files
// that no longer exist are skipped.
STARTHOOK_API HRESULT __stdcall StartFiles_Recent(int maxResults, StartFileCallback callback, void* context);

// Recent items from an app's jump list. appId is its AppUserModelID or, for apps without one,
// its shell:AppsFolder parsing name.
STARTHOOK_API HRESULT __stdcall StartFiles_JumpList(const wchar_t* appId, int maxResults, StartFileCallback callback,
                                                    void* context);

// Writes a cached PNG of the file's icon to iconDir and copies its path into buffer. Ordinary
// documents share one icon per extension; executables, shortcuts and folders are cached per path.
STARTHOOK_API HRESULT __stdcall StartFiles_GetIcon(const wchar_t* path, const wchar_t* iconDir, int size,
                                                   wchar_t* buffer, int bufferChars);

// Marker placed in dwExtraInfo of input we inject; the hooks ignore input carrying it.
#define STARTHOOK_INJECT_MARKER ((ULONG_PTR)0x57535452)
