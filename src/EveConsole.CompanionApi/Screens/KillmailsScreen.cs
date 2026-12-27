using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The latest kills and losses: the user's own, or every one the app has, and what each came to.</summary>
public sealed class KillmailsScreen(KillmailBrowserService kills, OwnerDirectory owners) : ICompanionScreen
{
    private const int Most = 100, Attackers = 50;
    private const string Personal = "personal", All = "all";

    public string Id   => "killmails";
    public string Name => ShellText.NavKillmails;
    public string Icon => "skull";
    public string Heading => ShellText.NavGroupCorp;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ct).ConfigureAwait(false);

        var show = ask.Show == All ? All : Personal;
        HashSet<long> mine = [.. (await owners.CharactersAsync(ct).ConfigureAwait(false)).Select(c => c.Id)];
        var list = await kills.GetListAsync(0, Most, involvedCharacterIds: show == Personal ? mine : null, ct: ct).ConfigureAwait(false);
        return Say.Listed(new(AppClock.UtcNow, [], Show: show, Find: "here", Empty: PhoneText.KillmailsNone, Note: list.HasMore ? string.Format(PhoneText.NewestOnly, Most) : null,
            Choices: [new(Personal, CorpText.KillTabPersonal), new(All, CorpText.KillTabAll)]), list.Rows, k => Row(k, mine.Contains(k.VictimCharId), show == Personal));
    }

    internal static ScreenRow Row(KillmailListRow k, bool lost, bool personal) =>
        new(SdeNames.Type(k.VictimShipTypeId, k.ShipName), Say.Lines(Say.Dots(k.VictimName, SdeNames.NpcCorporation(k.VictimCorpId, k.VictimCorp)),
                Say.Dots($"{SdeNames.SolarSystem(k.SystemId, k.SystemName)} {SecurityLevel.Text(k.SecurityStatus)}", SdeNames.Region(k.RegionId, k.RegionName))),
            k.TotalIsk > 0 ? IskText.Short(k.TotalIsk) : null, Say.When(k.KillMailTime), Tone: lost ? "bad" : personal ? "good" : null, Picture: Say.Type(k.VictimShipTypeId),
            Opens: string.Create(CultureInfo.InvariantCulture, $"killmails/{k.KillMailId}"));

    private async Task<ScreenReply> OneAsync(string page, CancellationToken ct)
    {
        if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await kills.GetDetailAsync(id, ct).ConfigureAwait(false) is not { } k) throw new GoneException();
        var region = SdeNames.Region(k.RegionId, k.RegionName);
        return new(AppClock.UtcNow, Say.Filled(
        [
            new("",
            [
                new(CorpText.SeriesTotal, Value: IskText.Short(k.DestroyedIsk + k.DroppedIsk)), new(CorpText.ZkbDestroyed, Value: IskText.Short(k.DestroyedIsk)), new(PhoneText.KillDropped, Value: IskText.Short(k.DroppedIsk)),
            ], "figures"),
            new("",
            [
                new(k.VictimName.Length > 0 ? k.VictimName : SdeNames.NpcCorporation(k.VictimCorpId, k.VictimCorp), Say.Lines(Say.Dots(SdeNames.NpcCorporation(k.VictimCorpId, k.VictimCorp), k.VictimAlliance), Say.Dots(SdeNames.SolarSystem(k.SystemId, k.SystemName), region), k.LocationText),
                    Under: Say.When(k.KillMailTime), Picture: k.VictimCharId > 0 ? Say.Portrait(k.VictimCharId) : Say.Corporation(k.VictimCorpId), Opens: PeopleScreen.Pilot(k.VictimCharId)),
            ]),
            new(Say.Count(IntelText.ColAttackers, k.Attackers.Count), [.. k.Attackers.Take(Attackers).Select(Attacker)]),
            .. k.SlotGroups.Select(g => new ScreenSection(g.GroupName, [.. g.SubGroups.SelectMany(s => s.Items).Select(Item)])),
        ]), Title: SdeNames.Type(k.VictimShipTypeId, k.ShipName));
    }

    private static ScreenRow Attacker(KillmailAttackerRow a)
    {
        var corp = SdeNames.NpcCorporation(a.CorporationId, a.CorpName);
        var ship = a.ShipTypeId > 0 ? SdeNames.Type(a.ShipTypeId, a.ShipName) : null;
        return new(a.CharName.Length > 0 ? a.CharName : corp.Length > 0 ? corp : ship ?? "—", Say.Lines(Say.Dots(a.CharName.Length > 0 ? corp : null, a.AllianceName), Say.Dots(ship, a.WeaponTypeId > 0 && a.WeaponTypeId != a.ShipTypeId ? SdeNames.Type(a.WeaponTypeId, a.WeaponName) : null)),
            $"{a.DamageDone:N0}", a.FinalBlow ? PhoneText.FinalBlow : null, Picture: a.CharacterId > 0 ? Say.Portrait(a.CharacterId) : a.ShipTypeId > 0 ? Say.Type(a.ShipTypeId) : null, Opens: PeopleScreen.Pilot(a.CharacterId));
    }

    /// <summary>What was lost with the ship in red, what fell out of it in green, as the desktop has them.</summary>
    private static ScreenRow Item(KillmailItemRow i) =>
        new(SdeNames.Type(i.TypeId, i.TypeName), i.IsBpc ? MarketText.ContractItemBpc : i.IsBpo ? MarketText.ContractItemBpo : null, $"× {i.QtyDestroyed + i.QtyDropped:N0}", i.EstValue > 0 ? IskText.Short(i.EstValue) : null,
            Tone: i.QtyDropped > 0 ? "good" : "bad", Picture: Say.Type(i.TypeId, i.IsBpc ? PrintKind.Copy : i.IsBpo ? PrintKind.Original : PrintKind.None));
}
