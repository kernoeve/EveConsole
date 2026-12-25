using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>One of your characters as the header reads it: online or not, and for one who
/// is, where and in what — any of which a poll may not have filled in yet. The names are the
/// English; the ids are for naming them in the interface language.</summary>
internal sealed record OnlineCharacterRow(
    string Name, bool Online, bool Docked, string? System, string? Place, string? Hull, string? ShipName,
    int? SolarSystemId = null, long? StationId = null, int? ShipTypeId = null, long CharacterId = 0,
    long CorporationId = 0, long AllianceId = 0);

/// <summary>Which of your characters are online, and where.</summary>
internal static class OnlineCharacters
{
    /// <summary>
    /// Every character with a status row, with names looked up for the ones online.
    ///
    /// <para>⚠️ A plain join and then a lookup per name, never correlated left joins. Written as
    /// "from x in table.Where(matches s).DefaultIfEmpty()" once per name, this needed SQL's
    /// APPLY, which SQLite does not have: on every SQLite database the query threw, the catch in
    /// the caller swallowed it, and the header showed a dot with no words beside it. Only
    /// PostgreSQL, which has APPLY, ever saw it work.</para>
    /// </summary>
    internal static async Task<List<OnlineCharacterRow>> ReadAsync(
        AppDbContext db, CancellationToken ct = default)
    {
        var statuses = await (
            from s in db.CharacterStatuses.AsNoTracking()
            join c in db.Characters.AsNoTracking() on s.CharacterId equals c.Id
            select new
            {
                c.Id, c.Name, s.Online, s.SolarSystemId, s.StationId, s.StructureId, s.ShipTypeId, s.ShipName,
                c.CorporationId, c.AllianceId,
            }).ToListAsync(ct);

        // Names only for who is online — nothing else is shown. A character who has just logged
        // in may not have had a location or ship poll yet, and is still counted.
        var here = statuses.Where(s => s.Online).ToList();
        var systemIds    = here.Where(s => s.SolarSystemId is not null).Select(s => s.SolarSystemId!.Value).Distinct().ToList();
        var shipIds      = here.Where(s => s.ShipTypeId is not null).Select(s => s.ShipTypeId!.Value).Distinct().ToList();
        var stationIds   = here.Where(s => s.StationId is not null).Select(s => (int)s.StationId!.Value).Distinct().ToList();
        var structureIds = here.Where(s => s.StructureId is not null).Select(s => s.StructureId!.Value).Distinct().ToList();

        var systems  = await db.SdeSolarSystems.AsNoTracking().Where(x => systemIds.Contains(x.SolarSystemId))
            .ToDictionaryAsync(x => x.SolarSystemId, x => x.Name, ct);
        var ships    = await db.SdeTypes.AsNoTracking().Where(x => shipIds.Contains(x.TypeId))
            .ToDictionaryAsync(x => x.TypeId, x => x.Name, ct);
        var stations = await db.SdeStations.AsNoTracking().Where(x => stationIds.Contains(x.StationId))
            .ToDictionaryAsync(x => (long)x.StationId, x => x.Name, ct);

        // The docked place from every table that names one — three for player structures — so a
        // pilot in a Keepstar reads as being in it rather than merely in its system. The first
        // table to name it wins, in the order these were always read.
        var structures = new Dictionary<long, string>();
        void Name(IEnumerable<(long Id, string Name)> found)
        {
            foreach (var (id, name) in found)
                if (!string.IsNullOrEmpty(name)) structures.TryAdd(id, name);
        }
        if (structureIds.Count > 0)
        {
            Name((await db.Structures.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
            Name((await db.EsiStructureNames.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
            Name((await db.EsiCorpStructures.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
        }

        return statuses.Select(s => new OnlineCharacterRow(
            s.Name,
            s.Online,
            Docked: s.StationId != null || s.StructureId != null,
            System: s.SolarSystemId is int sys ? systems.GetValueOrDefault(sys) : null,
            Place:  s.StationId is long sta && stations.TryGetValue(sta, out var station) ? station
                  : s.StructureId is long str ? structures.GetValueOrDefault(str) : null,
            Hull:   s.ShipTypeId is int hull ? ships.GetValueOrDefault(hull) : null,
            s.ShipName,
            SolarSystemId: s.SolarSystemId, StationId: s.StationId, ShipTypeId: s.ShipTypeId, CharacterId: s.Id,
            CorporationId: s.CorporationId, AllianceId: s.AllianceId ?? 0)).ToList();
    }
}
