namespace Doorstep.Apps;

/// <summary>
/// In-memory app ranking. A few hundred apps take well under a millisecond, so this runs
/// synchronously on every keystroke.
/// </summary>
internal static class AppSearch
{
    /// <summary>
    /// Best first, with each app's score. A score under 500 is a weak match: letters inside a
    /// word, or scattered through the name.
    /// </summary>
    public static List<(AppEntry App, int Score)> Rank(string query, IReadOnlyList<AppEntry> apps, Func<AppEntry, int> launchCount, int max = 12)
    {
        string q = query.Trim().ToLowerInvariant();
        if (q.Length == 0)
            return [];

        string[] tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        q = string.Join(' ', tokens);
        var scored = new List<(AppEntry App, int Score)>();
        foreach (var app in apps)
        {
            int score = app.SearchName == q ? 2000                 // The whole name beats any other match...
                : app.TargetStem == q ? 1900                   // ...then the program's: "cmd" -> Command Prompt
                : tokens.Length == 1 ? Score(app, q) : ScoreTokens(app, tokens);
            if (score <= 0)
                continue;
            // Frequently used apps win ties and near-ties.
            score += Math.Min(launchCount(app) * 15, 150);
            scored.Add((app, score));
        }

        scored.Sort((a, b) =>
        {
            int byScore = b.Score.CompareTo(a.Score);
            return byScore != 0 ? byScore : a.App.Name.Length.CompareTo(b.App.Name.Length);
        });
        return scored.Take(max).ToList();
    }

    internal static int Score(AppEntry app, string q)
    {
        string name = app.SearchName;

        if (name.StartsWith(q, StringComparison.Ordinal))
            return 1000 - Math.Min(name.Length - q.Length, 100);   // "note" -> Notepad

        int wordStart = IndexOfWordStart(name, q);
        if (wordStart >= 0)
            return 800 - Math.Min(wordStart, 100);                 // "code" -> Visual Studio Code

        if (q.Length >= 2 && app.Initials.StartsWith(q, StringComparison.Ordinal))
            return 700;                                            // "vsc" -> Visual Studio Code

        if (app.TargetStem is { } stem && stem.StartsWith(q, StringComparison.Ordinal))
            return 650;                                            // "powersh" -> Windows PowerShell

        int substring = name.IndexOf(q, StringComparison.Ordinal);
        if (substring >= 0)
            return 500 - Math.Min(substring, 100);

        // Loose subsequence ("ntpd" -> Notepad), only when the letters sit close together;
        // otherwise long names match almost anything.
        int gaps = SubsequenceGaps(name, q);
        if (q.Length >= 3 && gaps >= 0 && gaps <= q.Length * 2)
            return 200 - gaps * 10;

        return 0;
    }

    /// <summary>Every token must appear in the name; word-start matches score higher.</summary>
    private static int ScoreTokens(AppEntry app, string[] tokens)
    {
        int total = 0;
        foreach (string token in tokens)
        {
            if (IndexOfWordStart(app.SearchName, token) >= 0)
                total += 300;
            else if (app.SearchName.Contains(token, StringComparison.Ordinal))
                total += 150;
            else
                return 0;
        }
        return total;
    }

    private static int IndexOfWordStart(string name, string q)
    {
        int index = name.IndexOf(q, StringComparison.Ordinal);
        while (index > 0)
        {
            if (!char.IsLetterOrDigit(name[index - 1]))
                return index;
            index = name.IndexOf(q, index + 1, StringComparison.Ordinal);
        }
        return index == 0 ? 0 : -1;
    }

    /// <summary>Number of skipped chars if q is a subsequence of name, else -1.</summary>
    private static int SubsequenceGaps(string name, string q)
    {
        int qi = 0, gaps = 0, last = -1;
        for (int i = 0; i < name.Length && qi < q.Length; i++)
        {
            if (name[i] == q[qi])
            {
                if (last >= 0)
                    gaps += i - last - 1;
                last = i;
                qi++;
            }
        }
        return qi == q.Length ? gaps : -1;
    }
}
