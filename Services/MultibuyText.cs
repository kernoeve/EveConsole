using System.Globalization;

namespace EveConsole.Services;

/// <summary>
/// Text for the game's multibuy window: one "English name, tab, quantity" line per item type.
///
/// <para>⚠️ English names and invariant digits. The game reads the names in English whatever
/// language the client shows, and a German "150.000" would be read as 150. Lines of the same
/// type are summed into one, and the list is sorted by name so the same list copies the same
/// way twice.</para>
/// </summary>
public static class MultibuyText
{
    public static string Format(IEnumerable<(int TypeId, string Name, long Quantity)> lines) =>
        string.Join(Environment.NewLine, lines
            .Where(l => l.TypeId > 0 && l.Quantity > 0 && !string.IsNullOrWhiteSpace(l.Name))
            .GroupBy(l => l.TypeId)
            .OrderBy(g => g.First().Name, StringComparer.Ordinal)
            .Select(g => g.First().Name + "\t" + g.Sum(l => l.Quantity).ToString(CultureInfo.InvariantCulture)));
}
