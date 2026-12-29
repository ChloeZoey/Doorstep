# Contributing

Bug reports and pull requests are welcome.

## Reporting a bug

Include your Windows version (run `winver`), the menu style you use, and what you expected to
happen. `%LOCALAPPDATA%\Doorstep\error.log` can help, but it may contain file paths and names,
so check it before posting.

## Changing code

- Build with `.\build.ps1`. Test bigger changes with `.\build.ps1 -Publish` too: the Release build
  uses NativeAOT, and some code works in Debug but fails there.
- Keep code safe for NativeAOT: use `x:Bind` rather than `Binding`, `LibraryImport` rather than
  `DllImport`, and make classes bound from XAML `public partial`.
- Never block in the hook callbacks in `StartHook.cpp`. Windows silently removes slow hooks.
- Keep the menu quick to open and light on memory.

By contributing, you agree that your work is licensed under the same terms as the project: GPL 3.0
with the additional permission in [LICENSE-EXCEPTION.md](LICENSE-EXCEPTION.md).
