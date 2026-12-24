using EveConsole.Data.Legacy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;

namespace EveConsole.Data;

/// <summary>
/// Compares a database with what a migration says it creates, and adds what is not there.
///
/// <para>For a database from before the migrations, once the old patches (<see cref="LegacySqliteSchema"/>,
/// <see cref="LegacyPostgresSchema"/>) have run over it. They were lists kept by hand, on SQLite with
/// their errors swallowed, and a column one of them forgot is a screen that throws. The baseline is
/// about to be recorded as applied, so this is the last moment anything will look.</para>
/// </summary>
internal static class SchemaRepair
{
    /// <summary>
    /// Tables the SDE and Hoboleaks imports own. ⚠️ The SDE import adds a column of its own for every
    /// field CCP adds to a file (SdeCompleteness), typed from the data and always nullable, so one the
    /// model takes up later can be there already in the wrong shape. All of it is downloaded again on
    /// demand, so here a column in the wrong shape is replaced; anywhere else it is only reported.
    /// </summary>
    public static bool IsImported(string table) =>
        table.StartsWith("Sde", StringComparison.Ordinal) || table.StartsWith("Hobo", StringComparison.Ordinal);

    /// <param name="Added">What was missing and has been added.</param>
    /// <param name="Differs">Columns of another type than the migration gives them, left as they are.</param>
    public sealed record Result(IReadOnlyList<string> Added, IReadOnlyList<string> Differs);

    public static Result Run(DbContext db, IReadOnlyList<MigrationOperation> migration)
    {
        var have    = SchemaCatalog.Read(db);
        var added   = new List<string>();
        var differs = new List<string>();
        var todo    = new List<MigrationOperation>();

        foreach (var table in migration.OfType<CreateTableOperation>())
        {
            if (!have.Has(table.Name))
            {
                todo.Add(table);
                added.Add($"table {table.Name}");
                continue;
            }

            foreach (var column in table.Columns)
            {
                var found = have.Find(table.Name, column.Name);
                if (found is null)
                {
                    todo.Add(AddColumn(db, column));
                    added.Add($"column {table.Name}.{column.Name}");
                }
                else if (!string.Equals(found.Type, column.ColumnType, StringComparison.OrdinalIgnoreCase)
                         || found.Nullable && !column.IsNullable)
                {
                    var how = $"{table.Name}.{column.Name}: {Describe(found.Type, found.Nullable)}, not {Describe(column.ColumnType, column.IsNullable)}";
                    if (!IsImported(table.Name) || found.Fixed) { differs.Add(how); continue; }
                    todo.Add(Drop(found));
                    todo.Add(AddColumn(db, column));
                    added.Add($"column {how}");
                }
            }
        }

        foreach (var index in migration.OfType<CreateIndexOperation>().Where(i => !have.Indexes.Contains(i.Name)))
        {
            todo.Add(index);
            added.Add($"index {index.Name}");
        }

        Execute(db, todo);
        return new Result(added, differs);

        static string Describe(string? type, bool nullable) => nullable ? $"{type} NULL" : $"{type} NOT NULL";
    }

    /// <summary>
    /// Takes away what the SDE import made for itself where a migration is about to create it: the
    /// same column or table, which the migration would otherwise fail on. True when it took anything,
    /// and the SDE then has to be imported again to fill what the migration makes.
    /// </summary>
    public static bool ClearTheWay(DbContext db, IEnumerable<MigrationOperation> migration)
    {
        var have = SchemaCatalog.Read(db);
        var todo = new List<MigrationOperation>();
        foreach (var operation in migration)
            switch (operation)
            {
                case AddColumnOperation c when IsImported(c.Table) && have.Find(c.Table, c.Name) is { } found:
                    todo.Add(Drop(found));
                    break;
                case CreateTableOperation t when IsImported(t.Name) && have.Has(t.Name):
                    todo.Add(new DropTableOperation { Name = t.Name });
                    break;
            }
        Execute(db, todo);
        return todo.Count > 0;
    }

    /// <summary>⚠️ Not a DropColumnOperation: for SQLite EF turns that into rebuilding the whole table,
    /// which cannot be done inside a transaction. Both engines take the plain statement.</summary>
    private static SqlOperation Drop(SchemaCatalog.Column column) =>
        new() { Sql = $"ALTER TABLE \"{column.Table}\" DROP COLUMN \"{column.Name}\"" };

    /// <summary>
    /// The column as an addition to a table with rows in it. ⚠️ A NOT NULL one needs a default for
    /// those rows, and gets the value the entity starts with: <c>= true</c> in C# is not a default the
    /// database knows about, and false is not what the person never having chosen means.
    /// </summary>
    private static AddColumnOperation AddColumn(DbContext db, AddColumnOperation column) => new()
    {
        Table = column.Table, Name = column.Name, ClrType = column.ClrType, ColumnType = column.ColumnType,
        MaxLength = column.MaxLength, IsNullable = column.IsNullable,
        DefaultValue = column.DefaultValue ?? (column.IsNullable ? null : InitialValue(db, column)),
    };

    /// <summary>What a new entity holds in this column, as the database stores it; the type's own zero
    /// or empty value where no entity says.</summary>
    internal static object InitialValue(DbContext db, AddColumnOperation column)
    {
        var entity = db.Model.GetEntityTypes().FirstOrDefault(e => e.GetTableName() == column.Table);
        var property = entity?.GetProperties().FirstOrDefault(p => p.GetColumnName() == column.Name);
        if (property?.PropertyInfo is { } member && Activator.CreateInstance(entity!.ClrType) is { } fresh
            && member.GetValue(fresh) is { } value)
            return property.GetRelationalTypeMapping().Converter?.ConvertToProvider(value) ?? value;

        return column.ClrType == typeof(string) ? ""
             : column.ClrType == typeof(byte[]) ? Array.Empty<byte>()
             : Activator.CreateInstance(column.ClrType)!;
    }

    private static void Execute(DbContext db, IReadOnlyList<MigrationOperation> operations)
    {
        if (operations.Count == 0) return;
        var commands = db.GetService<IMigrationsSqlGenerator>()
            .Generate(operations, db.GetService<IDesignTimeModel>().Model);
        db.GetService<IMigrationCommandExecutor>().ExecuteNonQuery(commands, db.GetService<IRelationalConnection>());
    }
}
