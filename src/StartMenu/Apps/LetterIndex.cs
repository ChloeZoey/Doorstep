using System.Globalization;
using System.Text;
using Windows.Globalization.Collation;

namespace Doorstep.Apps;

/// <summary>
/// The headings of the A-to-Z list. Windows knows which ones a language uses (А to Я, あ to わ, ㄱ
/// to ㅎ, Å Ä Ö after Z) and which one a name goes under. Digits and symbols share "#".
/// </summary>
internal sealed class LetterIndex
{
    public const string Symbols = "#";

    private readonly CharacterGroupings? _groupings;
    private readonly Dictionary<string, int> _order = new(StringComparer.Ordinal);

    public LetterIndex(string language)
    {
        try
        {
            _groupings = language.Length > 0 ? new CharacterGroupings(language) : new CharacterGroupings();
            foreach (var group in _groupings)
                _order.TryAdd(Clean(group.Label), _order.Count);
        }
        catch (Exception ex)
        {
            Storage.ErrorLog.Write($"Letters for {language}", ex); // Then only A to Z.
            _groupings = null;
        }
    }

    /// <summary>For the language that names are sorted by.</summary>
    public static LetterIndex Current { get; } = new(CultureInfo.CurrentCulture.Name);

    public string HeadingOf(string name)
    {
        name = name.TrimStart();
        if (name.Length == 0)
            return Symbols;
        string heading = _groupings is null ? "" : Clean(_groupings.Lookup(name));
        if (heading.Length > 0 && heading != Symbols)
            return heading;
        // Not in this language's alphabet. A Latin letter still says more than "#".
        char letter = char.ToUpperInvariant(name.Normalize(NormalizationForm.FormD)[0]);
        return char.IsAsciiLetterUpper(letter) ? letter.ToString() : Symbols;
    }

    /// <summary>Sorts headings: symbols, then the language's own order.</summary>
    public int OrderOf(string heading) =>
        heading == Symbols ? -1 : _order.TryGetValue(heading, out int order) ? order : int.MaxValue;

    private static string Clean(string label)
    {
        // Chinese by pinyin: "拼音A", which Windows shows as "A".
        if (label.StartsWith("拼音", StringComparison.Ordinal))
            label = label[2..];
        return label.Length == 0 || !char.IsLetterOrDigit(label[0]) || char.IsAsciiDigit(label[0]) && label.Length == 1 ? Symbols : label;
    }
}
