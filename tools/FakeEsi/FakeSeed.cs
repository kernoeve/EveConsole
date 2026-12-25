using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Tools.FakeEsi;

/// <summary>
/// Puts a <see cref="FakeWorld"/> into the app's database the way a real install comes to hold it:
/// the map and the types as an SDE import leaves them, and the pilots and the corporation as signing
/// them in leaves them — a row with the refresh token and the scopes, and the token handed to the
/// ESI client, as the Settings sign-in does.
/// </summary>
public static class FakeSeed
{
    /// <summary>The map and the types, as far as the SDE goes.</summary>
    public static async Task MapAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (await db.SdeSolarSystems.AnyAsync(s => s.SolarSystemId == FakeWorld.SysAlpha, ct)) return;

        db.SdeRegions.Add(new SdeRegion { RegionId = FakeWorld.Region, Name = "Reg-Alpha" });
        db.SdeConstellations.Add(new SdeConstellation
        {
            ConstellationId = FakeWorld.Constellation, RegionId = FakeWorld.Region, Name = "Con-Alpha",
        });
        foreach (var (id, name, security) in FakeWorld.Systems)
            db.SdeSolarSystems.Add(new SdeSolarSystem
            {
                SolarSystemId = id, Name = name, RegionId = FakeWorld.Region, ConstellationId = FakeWorld.Constellation,
                Security = security,
            });
        foreach (var (id, system, name) in FakeWorld.Stations)
            db.SdeStations.Add(new SdeStation
            {
                StationId = (int)id, SolarSystemId = system, Name = name, RegionId = FakeWorld.Region,
                ConstellationId = FakeWorld.Constellation,
            });

        foreach (var category in FakeWorld.Types.Select(t => t.Category).Distinct())
            db.SdeCategories.Add(new SdeCategory { CategoryId = category, Name = $"Test Category {category}", Published = true });
        foreach (var (group, category) in FakeWorld.Types.Select(t => (t.Group, t.Category)).Distinct())
            db.SdeGroups.Add(new SdeGroup { GroupId = group, CategoryId = category, Name = $"Test Group {group}", Published = true });
        foreach (var (id, group, _, name, volume) in FakeWorld.Types)
            db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = volume, Published = true, PortionSize = 1 });

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The three pilots and the corporation, signed in. Alpha's roles are already on record, as on any
    /// install that has polled them before: what the corporation may be asked is worked out from them
    /// when it is added, and the first roles poll then finds nothing changed.
    /// </summary>
    public static async Task OwnersAsync(AppDbContext db, FakeWorld world, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        Character Pilot(long id, string name, string refresh, IEnumerable<string> scopes) => new()
        {
            Id = id, Name = name, CorporationId = FakeWorld.CorpId, AllianceId = FakeWorld.AllianceId,
            RefreshToken = refresh, GrantedScopes = string.Join(' ', scopes), LastUpdated = now,
            AccessTokenExpiresAt = now.AddMinutes(20),
        };

        db.Characters.Add(Pilot(world.Alpha.Id, world.Alpha.Name, world.Alpha.Account.RefreshToken, world.Alpha.RecordedScopes));
        db.Characters.Add(Pilot(world.Bravo.Id, world.Bravo.Name, world.Bravo.Account.RefreshToken, world.Bravo.RecordedScopes));
        db.Characters.Add(Pilot(world.Charlie.CharacterId, world.Charlie.CharacterName, world.Charlie.RefreshToken, world.Charlie.Scopes));

        void Roles(IEnumerable<string> roles, string type) =>
            db.EsiRoles.AddRange(roles.Select(r => new CharacterRole { CharacterId = world.Alpha.Id, Role = r, RoleType = type }));
        Roles(world.Alpha.Roles.Roles, "role");
        Roles(world.Alpha.Roles.RolesAtHq, "role_at_hq");
        Roles(world.Alpha.Roles.RolesAtBase, "role_at_base");
        Roles(world.Alpha.Roles.RolesAtOther, "role_at_other");

        var alphaRoles = world.Alpha.Roles.Roles.Concat(world.Alpha.Roles.RolesAtHq)
            .Concat(world.Alpha.Roles.RolesAtBase).Concat(world.Alpha.Roles.RolesAtOther);
        db.Corporations.Add(new Corporation
        {
            Id = world.Corp.Id, Name = world.Corp.Name, Ticker = world.Corp.Ticker, AuthCharacterId = world.Alpha.Id,
            RefreshToken = world.Corp.Account.RefreshToken, GrantedScopes = string.Join(' ', world.Corp.Account.Scopes),
            AccessTokenExpiresAt = now.AddMinutes(20), LastUpdated = now,
            DeniedEndpoints = EveConsole.Services.Polling.EsiEndpoints.ComputeDeniedCorpEndpoints(alphaRoles),
        });

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Hands the refresh tokens to the ESI client, as signing in does: the first call refreshes them.</summary>
    public static void Register(EsiClient esi, FakeWorld world)
    {
        esi.RegisterCharacter(world.Alpha.Id, world.Alpha.Account.RefreshToken);
        esi.RegisterCharacter(world.Bravo.Id, world.Bravo.Account.RefreshToken);
        esi.RegisterCharacter(world.Charlie.CharacterId, world.Charlie.RefreshToken);
        esi.RegisterCorporation(world.Corp.Id, world.Corp.Account.RefreshToken);
        DataChanges.Announce(DataArea.Owners);
    }
}
