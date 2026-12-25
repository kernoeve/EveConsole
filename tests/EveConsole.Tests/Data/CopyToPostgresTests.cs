using EveConsole.Data;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Tests.Data;

/// <summary>Moving a database to a PostgreSQL server, and putting a dump of one back.</summary>
public class CopyToPostgresTests
{
    /// <summary>What Npgsql works out a parameter type for unaided. Anything else needs a converter.</summary>
    private static readonly HashSet<Type> Writable =
    [
        typeof(bool), typeof(byte), typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal),
        typeof(string), typeof(char), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid), typeof(byte[]),
    ];

    /// <summary>
    /// ⚠️ Every property of every entity: the copy was once tried on three tables chosen by hand,
    /// and then failed on a user's first real one at the first enum it met.
    /// </summary>
    [Fact]
    public void The_copy_can_write_every_property()
    {
        using var db = new PostgresMigrationsContextFactory().CreateDbContext([]);
        foreach (var property in db.Model.GetEntityTypes().SelectMany(e => e.GetProperties()).Where(p => p.PropertyInfo is not null))
        {
            var sent = property.GetTypeMapping().Converter?.ProviderClrType ?? property.ClrType;
            sent = Nullable.GetUnderlyingType(sent) ?? sent;
            Expect.Check(Writable.Contains(sent), $"{property.DeclaringType.DisplayName()}.{property.Name} reaches the writer as {sent.Name}");
        }
    }

    [Fact]
    public void The_tables_of_a_dump_are_read_from_its_list() => Assert.Equal(["Alarms", "Characters"], PgRestoreService.TablesListed("""
        ;
        ; Archive created at 2026-12-24 10:00:00
        ;     TOC Entries: 1409
        ;
        215; 1259 16386 TABLE public Alarms eveconsole
        216; 1259 16390 TABLE public Characters eveconsole
        217; 1259 16391 SEQUENCE public Alarms_Id_seq eveconsole
        4242; 0 16386 TABLE DATA public Alarms eveconsole
        3801; 2606 16396 CONSTRAINT public Alarms PK_Alarms eveconsole
        """).Order());

    [Fact]
    public void Every_table_the_app_makes_is_known() => Expect.Check(
        DatabaseUpgrade.PostgresTables() is { Count: > 280 } made && made.IsSupersetOf(["Characters", "ServiceSecrets", "EsiAssetsPolled", "__EFMigrationsHistory"]),
        "the baseline's tables, those without an entity and EF's own");
}
