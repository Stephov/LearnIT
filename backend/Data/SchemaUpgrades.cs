using Microsoft.EntityFrameworkCore;

namespace LearnIT.Api.Data;

public static class SchemaUpgrades
{
    public static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        await AddColumnIfMissingAsync(db, "Questions", "ExpectedAnswer", "TEXT NOT NULL DEFAULT ''", cancellationToken);
        await AddColumnIfMissingAsync(db, "Questions", "IsFavorite", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
        await AddColumnIfMissingAsync(db, "Attempts", "ExpectedAnswer", "TEXT", cancellationToken);
        await AddColumnIfMissingAsync(db, "Attempts", "SourceQuestionId", "TEXT", cancellationToken);
    }

    private static async Task AddColumnIfMissingAsync(
        AppDbContext db,
        string table,
        string column,
        string sqlType,
        CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(1));
        }

        if (names.Contains(column, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        var sql = "ALTER TABLE " + table + " ADD COLUMN " + column + " " + sqlType;
        await db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }
}
