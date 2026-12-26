using EveConsole.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EveConsole.Tools.IntelCheck;

/// <summary>
/// A database as one from before the migrations has it: the first migration's tables and columns, nothing a later one added, and no
/// record of any. Never made from today's model, which has what the later migrations are about to add.
/// </summary>
internal static class OldDatabase
{
    /// <summary>Makes a new database so, or takes one back to it, its rows kept.</summary>
    public static void Make(string connection, bool postgres)
    {
        using AppDbContext db = postgres
            ? new PostgresMigrationsContext(new DbContextOptionsBuilder<PostgresMigrationsContext>().UseNpgsql(connection).Options)
            : new SqliteMigrationsContext(new DbContextOptionsBuilder<SqliteMigrationsContext>().UseSqlite(connection).Options);
        db.GetService<IMigrator>().Migrate("Baseline");
        db.Database.ExecuteSqlRaw("""DROP TABLE "__EFMigrationsHistory" """);
    }
}
