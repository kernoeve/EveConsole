using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EveConsole.Data;

// One model, two sets of migrations, because the two engines give a column different types and
// SQLite cannot make every change PostgreSQL can. EF finds the migrations of a set by the context
// type they carry, so each set has a context of its own: AppDbContext under another name. Only
// DatabaseUpgrade and `dotnet ef` ever use these two; the app itself works through AppDbContext.

/// <summary>The SQLite migrations' context: Data/Migrations/Sqlite.</summary>
public sealed class SqliteMigrationsContext(DbContextOptions<SqliteMigrationsContext> options) : AppDbContext(options);

/// <summary>The PostgreSQL migrations' context: Data/Migrations/Postgres.</summary>
public sealed class PostgresMigrationsContext(DbContextOptions<PostgresMigrationsContext> options) : AppDbContext(options);

/// <summary>For <c>dotnet ef</c>, which only needs the engine: no database is opened to write a migration.</summary>
public sealed class SqliteMigrationsContextFactory : IDesignTimeDbContextFactory<SqliteMigrationsContext>
{
    public SqliteMigrationsContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteMigrationsContext>().UseSqlite("Data Source=design-time.invalid;Mode=ReadOnly").Options);
}

/// <inheritdoc cref="SqliteMigrationsContextFactory"/>
public sealed class PostgresMigrationsContextFactory : IDesignTimeDbContextFactory<PostgresMigrationsContext>
{
    public PostgresMigrationsContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresMigrationsContext>().UseNpgsql("Host=design-time.invalid;Database=eveconsole;Username=none").Options);
}
