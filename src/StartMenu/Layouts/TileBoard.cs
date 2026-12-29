using Doorstep.Storage;

namespace Doorstep.Layouts;

/// <summary>
/// The Windows 10 tile layout's rules, on the saved groups: tiles sit at cells of their group's
/// grid (a small tile is one cell, medium 2×2, wide 4×2, large 4×4), anywhere you put them, gaps
/// and all. A tile dropped on others pushes them down; rows left wholly empty close up.
/// </summary>
internal static class TileBoard
{
    public static (int W, int H) SizeOf(string size) => size switch
    {
        "Small" => (1, 1),
        "Wide" => (4, 2),
        "Large" => (4, 4),
        _ => (2, 2),
    };

    /// <summary>
    /// Brings the groups in step with the pins: places new pins (at the end of the last group),
    /// drops tiles no longer pinned, fits tiles into the group width and sorts out overlaps.
    /// True if anything changed.
    /// </summary>
    public static bool Sync(List<TileGroup> groups, IReadOnlyList<string> pins, Func<string, (int W, int H)> sizeOf, int width)
    {
        string before = Snapshot(groups);
        var pinned = new HashSet<string>(pins, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            group.Tiles.RemoveAll(t => !pinned.Contains(t.Id) || !seen.Add(t.Id));

        foreach (var group in groups)
        {
            foreach (var tile in group.Tiles)
            {
                var (w, _) = sizeOf(tile.Id);
                // Lined up again too: a small tile can be in an odd column when it's made bigger.
                if (tile.Col >= 0)
                    tile.Col = Align(Math.Min(tile.Col, width - w), w);
            }
            Resolve(group, [], sizeOf);
            foreach (var tile in group.Tiles.Where(t => t.Col < 0).ToList())
            {
                group.Tiles.Remove(tile);
                var (w, h) = sizeOf(tile.Id);
                (tile.Col, tile.Row) = FirstFree(group, w, h, width, sizeOf);
                group.Tiles.Add(tile);
            }
        }

        foreach (string pin in pins.Where(p => !seen.Contains(p)))
        {
            if (groups.Count == 0)
                groups.Add(new TileGroup());
            var last = groups[^1];
            var (w, h) = sizeOf(pin);
            var (col, row) = FirstFree(last, w, h, width, sizeOf);
            last.Tiles.Add(new TilePlace { Id = pin, Col = col, Row = row });
        }

        groups.RemoveAll(g => g.Tiles.Count == 0);
        foreach (var group in groups)
            CloseEmptyRows(group, sizeOf);
        return Snapshot(groups) != before;
    }

    /// <summary>
    /// Moves tiles to a cell of a group (or of a new group at the end, when the index is past the
    /// last), pushing whatever they land on down. The first goes to that cell; the others follow
    /// it in the order given, left to right and then down.
    /// </summary>
    public static void Place(List<TileGroup> groups, IReadOnlyList<string> ids, int groupIndex, int col, int row,
        Func<string, (int W, int H)> sizeOf, int width)
    {
        TileGroup? target = groupIndex >= 0 && groupIndex < groups.Count ? groups[groupIndex] : null;
        foreach (var group in groups)
            group.Tiles.RemoveAll(t => ids.Contains(t.Id, StringComparer.OrdinalIgnoreCase));
        if (target is null)
            groups.Add(target = new TileGroup());
        var moved = new TileGroup(); // On their own at first: they only make way for each other.
        foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (w, h) = sizeOf(id);
            var place = new TilePlace { Id = id };
            if (moved.Tiles.Count == 0)
            {
                place.Col = Math.Clamp(Align(col, w), 0, Math.Max(0, width - w));
                place.Row = Math.Max(0, Align(row, w));
            }
            else
            {
                (place.Col, place.Row) = FirstFree(moved, w, h, width, sizeOf, moved.Tiles[0].Col, moved.Tiles[0].Row);
            }
            moved.Tiles.Add(place);
        }
        target.Tiles.AddRange(moved.Tiles);
        Resolve(target, moved.Tiles, sizeOf);
        groups.RemoveAll(g => g.Tiles.Count == 0);
        foreach (var group in groups)
            CloseEmptyRows(group, sizeOf);
    }

    /// <summary>Small tiles go on any cell; bigger ones on every other, so they line up.</summary>
    public static int Align(int value, int w) => w == 1 ? value : value / 2 * 2;

    /// <summary>The group's height in cells.</summary>
    public static int Rows(TileGroup group, Func<string, (int W, int H)> sizeOf) =>
        group.Tiles.Count == 0 ? 0 : group.Tiles.Max(t => t.Row + sizeOf(t.Id).H);

    /// <summary>The first spot, row by row (from a cell on, if given), where a tile of this size fits.</summary>
    public static (int Col, int Row) FirstFree(TileGroup group, int w, int h, int width, Func<string, (int W, int H)> sizeOf,
        int fromCol = 0, int fromRow = 0)
    {
        int step = w == 1 ? 1 : 2, first = Align(fromRow, w);
        for (int row = first; ; row += step)
            for (int col = row == first ? Align(fromCol, w) : 0; col + w <= width; col += step)
                if (!group.Tiles.Any(t => t.Col >= 0 && Overlaps(t, sizeOf(t.Id), col, row, w, h)))
                    return (col, row);
    }

    /// <summary>
    /// Pushes tiles down until none overlap, top to bottom; the fixed ones (just dropped) stay.
    /// </summary>
    private static void Resolve(TileGroup group, IReadOnlyList<TilePlace> fixedTiles, Func<string, (int W, int H)> sizeOf)
    {
        var settled = new List<TilePlace>(fixedTiles);
        foreach (var tile in group.Tiles.Where(t => !fixedTiles.Contains(t) && t.Col >= 0).OrderBy(t => t.Row).ThenBy(t => t.Col))
        {
            var (w, h) = sizeOf(tile.Id);
            int step = w == 1 ? 1 : 2;
            tile.Row = Align(tile.Row, w);
            while (settled.Any(s => Overlaps(s, sizeOf(s.Id), tile.Col, tile.Row, w, h)))
                tile.Row += step;
            settled.Add(tile);
        }
    }

    /// <summary>Closes up pairs of rows with nothing in them, as Windows 10 did.</summary>
    private static void CloseEmptyRows(TileGroup group, Func<string, (int W, int H)> sizeOf)
    {
        int rows = Rows(group, sizeOf);
        for (int r = 0; r < rows;)
        {
            bool empty = !group.Tiles.Any(t => t.Row < r + 2 && t.Row + sizeOf(t.Id).H > r);
            if (!empty)
            {
                r += 2;
                continue;
            }
            foreach (var tile in group.Tiles.Where(t => t.Row >= r + 2))
                tile.Row -= 2;
            rows -= 2;
        }
    }

    private static bool Overlaps(TilePlace a, (int W, int H) size, int col, int row, int w, int h) =>
        a.Col < col + w && col < a.Col + size.W && a.Row < row + h && row < a.Row + size.H;

    private static string Snapshot(List<TileGroup> groups) =>
        string.Join("|", groups.Select(g => g.Name + ":" + string.Join(",", g.Tiles.Select(t => $"{t.Id}@{t.Col},{t.Row}"))));
}
