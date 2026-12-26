using System.Globalization;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>An asset row's values as the screen says them. What the query writes is the same in every language (<see cref="AssetList"/>).</summary>
public static class AssetText
{
    // ── Markers: what Base writes where it has no name of its own to give ────────
    //
    // ⚠️ Values, not text to show. The query writes them the same in every language, so its
    // sorting, its grouping (By Location groups on the location's name) and the filters behave the
    // same whatever the interface language. They become labels only where rows are read —
    // FormatValue for these grids, the Item Browser's Assets tab — and in
    // English each label reads exactly as its marker does.

    public const string UnknownStationMarker     = "<Unknown Station>";
    public const string UnknownSystemMarker      = "<Unknown System>";
    public const string UnknownStructureMarker   = "<Unknown Structure>";
    public const string UnresolvedLocationMarker = "<Unresolved - Please Refresh>";

    /// <summary>The Flag of a row in a running industry job — the blueprint, or the product not
    /// delivered yet — rather than in a hangar.</summary>
    public const string IndustryJobFlag = "Industry Job";

    /// <summary>A corporation hangar division the corporation has not named: this, then the
    /// division's number (1–7), as one step of the Container path.</summary>
    internal const string UnnamedDivisionMarker = "Division ";

    /// <summary>⚠️ How Base joins the steps of the Container path, as its SQL writes it.</summary>
    private const string ContainerSeparator = " > ";

    /// <summary>A Location Name as shown: a marker as its label, a real name as it is.</summary>
    public static string LocationLabel(string value) => value switch
    {
        UnknownStationMarker     => AssetsText.LocUnknownStation,
        UnknownSystemMarker      => AssetsText.LocUnknownSystem,
        UnknownStructureMarker   => AssetsText.LocUnknownStructure,
        UnresolvedLocationMarker => AssetsText.LocUnresolved,
        _                        => value,
    };

    /// <summary>A Flag as shown: the job marker as its label, the game's own flags as they are.</summary>
    public static string FlagLabel(string value) =>
        value == IndustryJobFlag ? AssetsText.FlagIndustryJob : value;

    /// <summary>A Container path as shown: each unnamed division in it as its label, every other
    /// step as the query gave it.</summary>
    public static string ContainerLabel(string value)
    {
        if (!value.Contains(UnnamedDivisionMarker, StringComparison.Ordinal)) return value;

        var steps = value.Split(ContainerSeparator);
        for (var i = 0; i < steps.Length; i++)
            if (steps[i].StartsWith(UnnamedDivisionMarker, StringComparison.Ordinal)
                && int.TryParse(steps[i].AsSpan(UnnamedDivisionMarker.Length),
                                System.Globalization.NumberStyles.None,
                                System.Globalization.CultureInfo.InvariantCulture, out var division)
                && division is >= 1 and <= 7)
                steps[i] = string.Format(AssetsText.DivisionNumbered, division);
        return string.Join(ContainerSeparator, steps);
    }

    // ── SDE names: shown in the interface language ───────────────────────────────
    //
    // ⚠️ Display only, like the markers above. Base writes every name in English, and the filters,
    // the sort and the aggregate tabs' grouping all run on that; a row's names are put into the
    // interface language only as it is read, by the ids the row carries beside them.

    /// <summary>The names in one row, as shown: types, groups, categories, systems and regions, NPC
    /// stations, and the container types on the Container path.</summary>
    internal static void ShowNames(Dictionary<string, string> row)
    {
        Show(row, "Type Name",    "Type Id",         SdeNames.Type);
        Show(row, "Group",        "Group Id",        SdeNames.Group);
        Show(row, "Category",     "Category Id",     SdeNames.Category);
        Show(row, "Solar System", "Solar System Id", SdeNames.SolarSystem);
        Show(row, "Region Name",  "Region Id",       SdeNames.Region);

        // An item in space: its place IS the solar system, and named by it. The detailed grid
        // carries the place as Root Location Id; By Location names the same id Location Id.
        var root = row.ContainsKey("Root Location Id") ? "Root Location Id" : "Location Id";
        var system = IdIn(row, "Solar System Id");
        if (system > 0 && IdIn(row, root) == system)
            Show(row, "Location Name", "Solar System Id", SdeNames.SolarSystem);

        // An NPC station, as Is Station says — the query's own tell, which the links go by too. A
        // player structure keeps the name its owner gave it.
        if (row.TryGetValue("Is Station", out var isStation) && isStation == "1")
            Show(row, "Location Name", root, SdeNames.Station);

        if (row.TryGetValue("Container", out var path) && path.Length > 0
            && row.TryGetValue("Container Type Ids", out var hops) && hops.Length > 0)
            row["Container"] = ContainerTypesShown(path, hops);

        // An original has no number of runs: its details are known (ME), and this is not.
        if (row.TryGetValue("ME", out var me) && me.Length > 0 && row.TryGetValue("Runs", out var runs) && runs.Length == 0)
            row["Runs"] = AssetsText.AssetRunsOriginal;

        if (row.TryGetValue("Since Poll", out var since) && since.Length > 0)
            row["Since Poll"] = SincePollShown(since);
    }

    /// <summary>
    /// "added|job 123, contract 456" as the screen says it: added or changed since the asset poll,
    /// and by what. Written in the same words in every language by AssetActivity, so the grid's
    /// filters see one value whatever the language; put into words only here.
    /// </summary>
    private static string SincePollShown(string raw)
    {
        var bar  = raw.IndexOf('|');
        var kind = bar < 0 ? raw : raw[..bar];
        var by   = bar < 0 ? "" : string.Join(", ", raw[(bar + 1)..].Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(f =>
            f.StartsWith("job ", StringComparison.Ordinal)      ? string.Format(AssetsText.SincePollJob, f[4..])
          : f.StartsWith("contract ", StringComparison.Ordinal) ? string.Format(AssetsText.SincePollContract, f[9..])
          : f.StartsWith("order ", StringComparison.Ordinal)    ? string.Format(AssetsText.SincePollOrder, f[6..])
          : f == "haul"                                         ? AssetsText.SincePollHaul
          : f == "bought"                                       ? AssetsText.SincePollBought
          : f));
        return string.Format(kind == "added" ? AssetsText.SincePollAdded : AssetsText.SincePollChanged, by);
    }

    private static void Show(Dictionary<string, string> row, string nameColumn, string idColumn,
                             Func<long, string, string> shown)
    {
        if (!row.TryGetValue(nameColumn, out var english) || english.Length == 0) return;
        var id = IdIn(row, idColumn);
        if (id > 0) row[nameColumn] = shown(id, english);
    }

    /// <summary>An id column of a row as read, or 0 where the row has none.</summary>
    private static long IdIn(Dictionary<string, string> row, string column) =>
        row.TryGetValue(column, out var text)
        && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0;

    /// <summary>
    /// A Container path with its container types in the interface language, from Base's Container
    /// and Container Type Ids — internal, like the labels above, for anything else that reads Base.
    ///
    /// <para>The path is the outermost container, then the division when there is one, then the
    /// containers inward; the ids are the containers alone, in the same order. So the first id is
    /// the first step and the others are the last steps, whatever a division's own name holds.</para>
    /// </summary>
    public static string ContainerTypesShown(string path, string hops)
    {
        var ids   = hops.Split(',');
        var steps = path.Split(ContainerSeparator);
        if (steps.Length < ids.Length) return path;   // not the shape Base writes: left as it is

        for (var i = 0; i < ids.Length; i++)
        {
            var at = i == 0 ? 0 : steps.Length - ids.Length + i;
            if (long.TryParse(ids[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var typeId))
                steps[at] = SdeNames.Type(typeId, steps[at]);
        }
        return string.Join(ContainerSeparator, steps);
    }

    /// <summary>One value of the query as text.</summary>
    internal static string FormatValue(string column, object value)
    {
        // The query's markers, shown as labels in the interface language (see the markers above).
        if (value is string text)
            switch (column)
            {
                case "Location Name": return LocationLabel(text);
                case "Container":     return ContainerLabel(text);
                case "Flag":          return FlagLabel(text);
            }

        // ⚠️ Build Cost is read straight from the build-cost table, where it is a decimal — TEXT on
        // SQLite, numeric on PostgreSQL — not the double the computed columns beside it are. It
        // missed the branch below and was shown raw, without the commas every other ISK column
        // has. Brought to the same type first, so it is formatted the same way.
        if (value is decimal m) value = (double)m;
        else if (value is string s && column is "Build Cost" or "Value" or "Value Per Unit" or "Total Value" or "ISK/m³"
                 && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            value = parsed;

        if (value is double d)
        {
            return column switch
            {
                "Security"                                    => d.ToString("F1"),
                "Volume" or "Total Volume"                   => d.ToString("N2"),
                "Value" or "Value Per Unit" or "Total Value" or "Build Cost" => d.ToString("N2"),
                "ISK/m³"                                     => d.ToString("N2"),
                _                                            => d.ToString("N2"),
            };
        }
        if (column == "Item Count" && value is long l) return l.ToString("N0");
        return value.ToString()!;
    }
}
