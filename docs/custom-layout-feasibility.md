# A fully custom, drag-around layout: is it feasible?

**Short answer: yes.** The app already builds menus from shared pieces, so a "Custom" style
mostly needs two new things: a way to place pieces on a grid, and an edit mode for moving them.
This is a moderate project, about the size of all four classic layouts together. Below are how it
would work, what is hard, and a plan in steps.

## What "custom" would mean

- **Widgets.** A Custom menu is made of pieces you choose and place yourself: search, pinned
  apps, all apps, Recommended, places, the account and power buttons, and so on.
- **Edit mode.** You enter it from the menu: right-click an empty spot, choose *Edit layout*.
  - Drag a widget to move it, and drag its corner to resize it.
  - Add widgets from a side panel, and remove them from their right-click menu.
  - Finish with *Done*, *Cancel* or *Reset*.
- **A starting point.** Copy any built-in style (Windows 11, 10, 7, XP, Plasma) as the starting
  layout, rather than starting from an empty box.

## Why it's feasible here

The layouts written so far are already built from shared parts:

| Widget | Already exists as |
| --- | --- |
| Search box + results | `SearchController` + `SearchResultsView` (every layout) |
| All apps A–Z with letters | `AllAppsList` (Windows 11, Windows 10) |
| Pinned grid (reorder, folders, drag-out) | Windows 11 pinned grid + `AttachFolderDrop` / `AttachDrag` |
| Resizable tiles | `Tile` + `TileGridView` (Windows 10) |
| Recommended / recent files | `RecommendedService` (Windows 11, Plasma History, XP Recent files) |
| Most used | `MenuContext.MostUsed` (7, XP, 10, Plasma) |
| Categories | `AppCategories` (Plasma) |
| Places / folder links | `ClassicParts.Link` + `AttachFolder` (7, XP, Windows 10 rail) |
| Programs tree / cascading menus | `ProgramsTree`, `CascadeMenu` (7, XP) |
| Account, power, footer | `MenuFooter`, `UserMenu`, `PowerMenu` |

Every action already lives in `MenuContext`, including launching, right-click menus, drag-out
and pins. A widget is therefore just a small `UserControl` that wraps one of these parts.

## How it would work

- **Saving.** The layout is saved in `settings.json` as a list of widgets. For example:
  `{ "widget": "Pinned", "column": 0, "row": 2, "columnSpan": 6, "rowSpan": 4, "options": { … } }`.
  The cells are a fixed grid (for example 40 × 40 px). This keeps everything aligned and
  survives resizing the menu.
- **Drawing.** One `Grid` with a row and column per cell. Each widget sits at its row and column
  with its spans. These are compiled controls, with no runtime XAML loading, so it stays safe for
  the Release build (NativeAOT).
- **Edit mode.** A transparent layer over the menu draws the grid lines and a handle on each
  widget. Dragging uses pointer capture and snaps to cells, like the menu's own resize edges do.
  Widgets aren't clickable during edit mode, so a drag can't launch an app.
- **Resizing the menu.** Widgets are in cells. A bigger menu adds cells to the right or bottom,
  and a widget can be set to stretch to the edge.

## What's hard (and how to handle it)

- **Overlaps and gaps while dragging.** Refuse a drop that would overlap another widget, and show
  the target cells in red. Don't push other widgets around, which gets confusing.
- **Keyboard order.** Arrow and Tab keys should follow the layout on screen. Sort widgets by
  row, then column, and give each one a `TabIndex` to match.
- **Speed.** Only lists that are actually used should load (lazy loading), and long lists should
  keep virtualization. This adds nothing to opening time if each widget builds its content when
  first shown, which is what the layouts do today.
- **Memory.** Every widget adds its own controls. A busy custom layout might cost 5–10 MB more
  than Windows 11. That's in line with the existing styles (about 49–55 MB private).
- **Staying open while editing.** The foreground watcher already keeps the menu open while its
  own pop-ups are up. Edit mode would pause hiding on focus loss until *Done*.

## Plan in steps

1. **Widget framework.** Add the widget interface and the saved format. Draw the layout from
   settings, with no edit mode yet. Include a "copy Windows 11 as Custom" starting layout.
2. **Edit mode.** Move, resize, add and remove widgets, with *Done*, *Cancel* and *Reset*, and
   save the result.
3. **Per-widget options.** For example: icon size and columns for Pinned, a count for Most used,
   which folders appear in Places, and a background for each widget.
4. **Polish.** Keyboard order, accessible names in edit mode, animations, and starting points
   copied from every built-in style.

## Questions to settle before building

- **Grid or free placement?** Should widgets snap to a grid (recommended: tidy, and works with
  resizing) or sit anywhere?
- **Several layouts?** Should one Custom layout be enough, or should you be able to keep several
  and switch between them?
- **New widget types?** Which, if any, should be added beyond the existing pieces? Examples: a
  clock, a weather line, quick settings, or a notes box.
