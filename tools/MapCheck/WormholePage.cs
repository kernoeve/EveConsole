using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>A wormhole system's page: its class and effect, and the signatures pasted there. Its systems are its own, and gone afterwards.</summary>
internal static class WormholePageChecks
{
    private const int Pulsar = 991_901, Class3 = 31_991_011, Calm = 31_991_012, Broken = 31_991_013, TheraLike = 31_991_014, Drifters = 31_991_015;

    public static async Task RunAsync(MapToolChecks.Parts p)
    {
        await using (var db = await p.Db.CreateDbContextAsync())
        {
            SdeSolarSystem Hole(int id, string name, int? cls, string look = "") => new()
            {
                SolarSystemId = id, Name = name, RegionId = RegDeep, ConstellationId = 21_991_005, Security = -1, IsWormhole = true, WormholeClassId = cls, VisualEffect = look,
            };
            db.SdeSolarSystems.AddRange(Hole(Class3, "Hole-Pulsar", 3), Hole(Calm, "Hole-Calm", 5), Hole(Broken, "Hole-Broken", 6, "SHATTEREDWORMHOLE_OVERLAY"),
                                        Hole(TheraLike, "Hole-Hub", 12), Hole(Drifters, "Hole-Drifters", 14));
            db.SdeTypes.Add(new SdeType { TypeId = Pulsar, Name = "Class 3 Pulsar Effects" });
            foreach (var (id, name, value) in new[] { (146, "shieldCapacityMultiplier", 1.58), (1465, "armorEm", 29.0), (1466, "armorKinetic", 29.0), (1500, "rechargeRate", 0.71), (990_999, "somethingNew", 1.1) })
            {
                if (!await db.SdeDogmaAttributes.AnyAsync(a => a.AttributeId == id)) db.SdeDogmaAttributes.Add(new SdeDogmaAttribute { AttributeId = id, Name = name });
                db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = Pulsar, AttributeId = id, Value = value });
            }
            await db.SaveChangesAsync();
        }

        var page = new SystemPageViewModel(p.SystemView, p.Kills, p.Servers, p.Signatures, p.Errors);
        async Task<(string Class, string Effect)> OpenAsync(int system)
        {
            await page.LoadAsync(system);
            return (page.WormholeClass, page.WormholeEffect);
        }

        // Static data imported before the effects were kept: said, and not taken for a system without one.
        Equal("wormhole page: effects not imported", ("C3", MapText.EffectNotRead), await OpenAsync(Class3));

        await using (var db = await p.Db.CreateDbContextAsync())
        {
            // As SdeCompleteness makes it of mapSecondarySuns.yaml.
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE "SdeMapSecondarySuns" ("Id" INTEGER PRIMARY KEY, "EffectBeaconTypeId" INTEGER, "SolarSystemId" INTEGER)""");
            await db.Database.ExecuteSqlAsync($"""INSERT INTO "SdeMapSecondarySuns" VALUES (1, {Pulsar}, {Class3})""");
        }
        Equal("wormhole page: class and effect", ("C3", MapText.EffectPulsar), await OpenAsync(Class3));
        Equal("wormhole page: what the effect changes, the resistances as one line and as a loss",
            string.Join('\n', $"{MapText.EffectShieldHp}: +58%", $"{MapText.EffectArmorResist}: -29%", $"{MapText.EffectCapRecharge}: -29%", "somethingNew: +10%"), page.WormholeEffectTip ?? "");
        Equal("wormhole page: no effect", ("C5", MapText.EffectNone), await OpenAsync(Calm));
        Check("wormhole page: no effect, no tooltip", page.WormholeEffectTip is null);
        Equal("wormhole page: shattered", string.Format(MapText.WormholeShattered, "C6"), (await OpenAsync(Broken)).Class);
        Equal("wormhole page: Thera by name", string.Format(MapText.WormholeThera, "C12"), (await OpenAsync(TheraLike)).Class);
        Equal("wormhole page: the Drifters' by name", string.Format(MapText.WormholeDrifter, "C14"), (await OpenAsync(Drifters)).Class);
        Equal("wormhole page: nothing on a system outside", ("", ""), await OpenAsync(S1));

        await SignaturesAsync(page, p);

        await using (var db = await p.Db.CreateDbContextAsync())
        {
            int[] mine = [Class3, Calm, Broken, TheraLike, Drifters];
            await db.SdeSolarSystems.Where(s => mine.Contains(s.SolarSystemId)).ExecuteDeleteAsync();
            await db.Database.ExecuteSqlRawAsync("""DROP TABLE "SdeMapSecondarySuns" """);
        }
    }

    /// <summary>Pasted, typed into, pasted again and cleared; and another system's list kept apart.</summary>
    private static async Task SignaturesAsync(SystemPageViewModel page, MapToolChecks.Parts p)
    {
        await page.LoadAsync(S3);
        var tab = page.Signatures;
        Check("signatures: none yet", !tab.HasRows && tab.Summary == "");
        await tab.PasteAsync("ABC-123\tCosmic Signature\tWormhole\tUnstable Wormhole\t100.0%\t4.2 AU\nDEF-456\tCosmic Signature\t\t\t3.1%\t9 AU\nGHI-789\tCosmic Signature\tGas Site\tMade-up Cloud\t100.0%\t1 AU");
        Equal("signatures: what the paste did", string.Format(MapText.SigPasted, 3, 0, 0), tab.Message);
        Check("signatures: a hole and one not known yet can be given a type, a gas site can't", tab.Rows.Select(r => r.CanLead).SequenceEqual([true, true, false]));

        tab.Rows[0].WormholeType = " K162 ";
        tab.Rows[0].LeadsTo = "W-Deep";
        // Asked again and again without waiting on the thread: saving needs it too.
        List<SystemSignature> kept = [];
        for (var tries = 0; tries < 100 && kept is not [{ WormholeType: "K162", LeadsTo: "W-Deep" }, ..]; tries++)
        {
            await Task.Delay(50);
            kept = await p.Signatures.ListAsync(S3);
        }
        Check("signatures: what is typed is kept", kept is [{ WormholeType: "K162", LeadsTo: "W-Deep" }, ..]);

        // The first of two saves held up: the second, which has the newer text, must still be the last.
        var held = new SystemSignaturesViewModel(new SignatureStore(new SlowOnce(p.Db)), p.Errors);
        await held.LoadAsync(S3);
        SlowOnce.Hold = 1;
        held.Rows[1].WormholeType = "B274";
        held.Rows[1].LeadsTo = "W-Later";
        await held.PasteAsync("");
        Check("signatures: a slow save doesn't undo the one after it", (await p.Signatures.ListAsync(S3))[1] is { WormholeType: "B274", LeadsTo: "W-Later" });

        var first = tab.Rows[0];
        await tab.PasteAsync("ABC-123\tCosmic Signature\t\t\t3.1%\t9 AU\nJKL-012\tCosmic Signature\t\t\t3.1%\t9 AU");
        Equal("signatures: the second paste", string.Format(MapText.SigPasted, 1, 1, 2), tab.Message);
        Check("signatures: the rows stay, with what was known", tab.Rows[0] == first && first.Name == "Unstable Wormhole" && first.LeadsTo == "W-Deep" && first.StateText == MapText.SigListed);
        Check("signatures: gone and new", tab.Rows.Count(r => r.IsGone) == 2 && tab.Rows.Single(r => r.IsNew).Code == "JKL-012" && tab.HasOver);

        await tab.PasteAsync("hello");
        Check("signatures: nothing from the scanner changes nothing", tab.Message == MapText.SigNothing && tab.Rows.Count == 4 && tab.Rows.Count(r => r.IsGone) == 2);

        await page.LoadAsync(S4);
        Check("signatures: another system's are its own", !tab.HasRows && tab.Message == "");
        await page.LoadAsync(S3);
        tab.ClearCommand.Execute().Subscribe();
        Check("signatures: gone ones cleared, the rest kept", await MapToolChecks.Until(() => tab.Rows.Count == 2 && !tab.HasOver));
    }

    /// <summary>The same database, whose next connection after <see cref="Hold"/> is set takes a while to come.</summary>
    private sealed class SlowOnce(IDbContextFactory<AppDbContext> inner) : IDbContextFactory<AppDbContext>
    {
        public static int Hold;

        public AppDbContext CreateDbContext() => inner.CreateDbContext();

        public async Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
        {
            if (Interlocked.Exchange(ref Hold, 0) == 1) await Task.Delay(400, ct);
            return await inner.CreateDbContextAsync(ct);
        }
    }
}
