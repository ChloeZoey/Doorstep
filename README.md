# Doorstep

A fast, customizable Start menu replacement for Windows 11, built with WinUI 3.

It opens with the Windows key, the taskbar's Start button or Ctrl+Esc, just like the menu it
replaces. It doesn't change any Windows files: close it and the normal Start menu is back.

> **Unfinished and vibecoded.** Doorstep is an early version (0.1), and its code was written by AI
> (Claude) under a person's direction. Expect bugs and rough edges, and look the code over before
> relying on it. Bug reports are welcome.

## Features

- **Seven menu styles.** Windows 11, Windows 10 with resizable tiles and groups, Windows 7,
  Windows XP with cascading menus, KDE Plasma, a full-screen Launchpad, and an unfinished
  preview of a new design ("Reimagined").
- **A tidier app list.** Admin and developer tools get their own section. Readmes, web links and
  uninstallers are left out, though search still finds them. Each program folder shows its main
  app, with the rest under **More from** in the right-click menu.
- **Search** for apps, files (from the Windows Search index), Settings pages, sums and
  commands. Web search is optional and off by default.
- **Pins and folders** you arrange by dragging. Hiding, unpinning and removing can be undone.
- **Resizable.** Drag the menu's edges; columns are added as it gets wider.
- **Appearance options:** acrylic, Mica or solid backgrounds, light or dark theme, corners and
  accent tint.

## Requirements

- Windows 11, version 22H2 or later
- A 64-bit Intel or AMD PC. The project has ARM64 build settings, but they are untested.

## Install

1. Download the zip from the repository's **Releases** page and extract it.
2. In the extracted folder, open PowerShell and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

This copies the menu to `%LOCALAPPDATA%\Programs\Doorstep`, adds a shortcut, sets it to start
when you sign in, and opens it. It doesn't need administrator rights. Add `-NoAutostart` if you
don't want it to start by itself.

Releases aren't code-signed, so Windows may show a SmartScreen warning.

### Over administrator windows (optional)

Windows doesn't let a normal program see key presses while an administrator window has focus, so
the Windows key opens the standard Start menu there. Installing with `-Elevated` fixes that:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Elevated
```

It asks for administrator rights once, then puts a small helper in Program Files and registers a
scheduled task that runs it as administrator. The menu itself never runs as administrator.

### Uninstall

In Windows' Settings, under Apps › Installed apps, or with:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Doorstep\uninstall.ps1"
```

Your settings and pins are kept unless you add `-RemoveData`.

## Settings

Open settings from the menu, or start the program again while it's running. Everything is stored
in `%LOCALAPPDATA%\Doorstep`; you can also edit `settings.json` there by hand. Comments in it are
lost the next time you change a setting in the app.

## Privacy

- The menu has no telemetry and makes no network connections of its own.
- To open on the Windows key and Start button, it uses system-wide keyboard and mouse hooks.
  They check only for the keys and clicks that open the menu, and don't record what you type. The
  code is in [StartHook.cpp](src/StartHook/StartHook.cpp).
- If you turn on web search, what you typed goes to your chosen search engine only when you pick
  the web result. It opens in your browser.
- Your app list, pins and settings, and an error log, stay in `%LOCALAPPDATA%\Doorstep`. The
  log can contain file paths, so check it before sharing it.

## Build from source

You need Visual Studio 2026 with the **Desktop development with C++** workload, a Windows 11 SDK
and the .NET 10 SDK.

```powershell
.\build.ps1 -Run       # Debug build, then start it
.\build.ps1 -Publish   # Release build in dist\x64
.\package.ps1          # Release zip from dist\x64
```

Close any copy running from `dist` before publishing, including its settings window.

| Folder | What's in it |
| --- | --- |
| `src/StartMenu` | The menu and settings window (C#, WinUI 3, compiled ahead of time with NativeAOT) |
| `src/StartHook` | Keyboard and mouse hooks, app list and file search (C++) |
| `src/StartHookHost` | The optional administrator helper (C++) |
| `docs` | Design notes |

See [CONTRIBUTING.md](CONTRIBUTING.md) if you'd like to help.

## License

Copyright (C) 2026 ChloeZoey. Licensed under the [GNU General Public License v3.0](LICENSE) only,
with an [additional permission](LICENSE-EXCEPTION.md) covering the Microsoft libraries it's
built with. Built copies include [third-party components](THIRD-PARTY-NOTICES.md).

This is an independent project, not affiliated with or endorsed by Microsoft, Apple or KDE.
Windows, Launchpad, KDE and Plasma are trademarks of their owners.
