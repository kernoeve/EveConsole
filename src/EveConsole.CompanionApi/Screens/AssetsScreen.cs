using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What the characters and their own corporations have, by place and what it is worth; and where something is.</summary>
public sealed class AssetsScreen(AssetList assets) : ICompanionScreen
{
    private const int Most = 200;
    private const string Places = "location", Systems = "system", Regions = "region";
    private static readonly FilterOp Is = new("", "="), Has = new("", "LIKE", useLike: true);

    public string Id   => "assets";
    public string Name => ShellText.NavAssets;
    public string Icon => "item";
    public string Heading => ShellText.NavGroupAssets;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var asOf = await assets.AsOfAsync(ct).ConfigureAwait(false);
        var note = asOf is null ? null : string.Format(PhoneText.AssetsAsOf, Say.When(asOf.Newest));
        if (ask.Page is { } page) return await AtAsync(page, ask.Find, note, ct).ConfigureAwait(false);
        if (ask.Find is { Length: > 1 } find)
            return await StacksAsync(new(AppClock.UtcNow, [], Find: "pc", Note: note, Empty: PhoneText.AssetsNone), new(true, [new("Type Name", Has, find)], "Value", true), true, ct).ConfigureAwait(false);

        var show = ask.Show is Systems or Regions ? ask.Show : Places;
        var by   = show switch { Systems => AssetTotals.System, Regions => AssetTotals.Region, _ => AssetTotals.Location };
        var (_, rows) = await assets.TotalsAsync(new(true, []), by, ct).ConfigureAwait(false);
        return Say.Listed(new(AppClock.UtcNow, [], Show: show, Find: "pc", Note: note, Empty: PhoneText.AssetsNone,
            Choices: [new(Places, AssetsText.TabByLocation), new(Systems, AssetsText.TabBySystem), new(Regions, AssetsText.TabByRegion)]), rows, r => Total(r, by));
    }

    /// <summary>A sum as short as a phone needs it; nothing where nothing is known to be worth anything.</summary>
    private static string? Isk(string shown) => double.TryParse(shown, NumberStyles.Number, CultureInfo.CurrentCulture, out var isk) && isk > 0 ? IskText.Short(isk) : null;
    private static string  Many(string shown) => long.TryParse(shown, NumberStyles.Number, CultureInfo.CurrentCulture, out var n) ? $"{n:N0}" : shown;

    private static string At(Dictionary<string, string> row, string column) => row.GetValueOrDefault(column) ?? "";

    private static ScreenRow Total(Dictionary<string, string> r, AssetTotals by)
    {
        var (name, about, id) = by switch
        {
            AssetTotals.Location => (AssetText.LocationLabel(At(r, "Location Name")), Say.Dots(At(r, "Solar System"), At(r, "Region Name")), At(r, "Location Id")),
            AssetTotals.System   => (At(r, "Solar System"), At(r, "Region Name"), At(r, "Solar System Id")),
            _                    => (At(r, "Region Name"), "", At(r, "Region Id")),
        };
        return new(name.Length > 0 ? name : "—", Say.Lines(about, Say.Dots($"{Many(At(r, "Item Count"))} ×", $"{At(r, "Total Volume")} m³")), Isk(At(r, "Total Value")), Opens: id.Length > 0 ? $"assets/{Of(by)}-{Digits(id)}" : null);
    }

    private static string Of(AssetTotals by) => by switch { AssetTotals.System => Systems, AssetTotals.Region => Regions, _ => Places };

    /// <summary>An id is written as a number is, with what stands between the thousands.</summary>
    private static string Digits(string shown) => string.Concat(shown.Where(char.IsAsciiDigit));

    private async Task<ScreenReply> AtAsync(string page, string? find, string? note, CancellationToken ct)
    {
        var parts = page.Split('-');
        if (parts.Length != 2 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) throw new GoneException();
        var (column, name) = parts[0] switch { Systems => ("Solar System Id", "Solar System"), Regions => ("Region Id", "Region Name"), Places => ("Root Location Id", "Location Name"), _ => throw new GoneException() };
        var here   = new ColumnFilter(column, Is, id.ToString(CultureInfo.InvariantCulture));
        var query  = new AssetQuery(true, find is { Length: > 1 } ? [here, new("Type Name", Has, find)] : [here], "Value", true);
        var stacks = await assets.PageAsync(query, 0, Most, ct).ConfigureAwait(false);
        var title  = stacks.Rows.Count > 0 ? AssetText.LocationLabel(At(stacks.Rows[0], name)) : null;
        return Stacks(new(AppClock.UtcNow, [], Title: title, Find: "pc", Note: note, Empty: PhoneText.AssetsNone), stacks, parts[0] != Places);
    }

    private async Task<ScreenReply> StacksAsync(ScreenReply screen, AssetQuery query, bool places, CancellationToken ct) =>
        Stacks(screen, await assets.PageAsync(query, 0, Most, ct).ConfigureAwait(false), places);

    private static ScreenReply Stacks(ScreenReply screen, TablePage page, bool places) =>
        Say.Listed(screen with { Note = Say.Lines(screen.Note, page.Total > Most ? string.Format(PhoneText.OnlyFirst, Most, page.Total) : null) }, page.Rows, r => Stack(r, places));

    private static ScreenRow Stack(Dictionary<string, string> r, bool places)
    {
        var place = AssetText.LocationLabel(At(r, "Location Name"));
        var holds = AssetText.ContainerLabel(At(r, "Container"));
        return new(At(r, "Type Name"), Say.Lines(places ? place : null, Say.Dots(At(r, "Owner Name"), holds)), Isk(At(r, "Value")), $"× {Many(At(r, "Quantity"))}", Picture: long.TryParse(Digits(At(r, "Type Id")), NumberStyles.None, CultureInfo.InvariantCulture, out var type) ? Say.Type(type) : null,
            More: Say.Filled(Say.Facts("",
                (AssetsText.ColQty, Many(At(r, "Quantity"))), (AssetsText.ColValue, Isk(At(r, "Value")) is { } isk ? $"{isk} ISK" : null), (AssetsText.ColVolume, At(r, "Total Volume") is { Length: > 0 } m3 ? $"{m3} m³" : null), (AssetsText.ColOwner, At(r, "Owner Name")), (AssetsText.ColLocation, place),
                (AssetsText.ColSystem, At(r, "Solar System")), (AssetsText.ColRegion, At(r, "Region Name")), (AssetsText.ColContainer, holds), (AssetsText.ColFlag, AssetText.FlagLabel(At(r, "Flag"))))));
    }
}
