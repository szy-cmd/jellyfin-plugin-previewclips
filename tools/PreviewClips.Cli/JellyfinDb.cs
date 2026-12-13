using System.Text.Json;
using Microsoft.Data.Sqlite;

/// <summary>Reads keyframes and intro/credits segments from a COPY of jellyfin.db (never the live file).</summary>
internal static class JellyfinDb
{
    public static List<double>? Keyframes(string db, string itemId)
    {
        using var c = Open(db);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select KeyframeTicks from KeyframeData where upper(ItemId) = upper($id)";
        cmd.Parameters.AddWithValue("$id", itemId);
        return cmd.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<List<long>>(json)!.Select(t => t / 10_000_000.0).ToList()
            : null;
    }

    /// <summary>(end of Intro segment, start of Outro segment), in seconds.</summary>
    public static (double? IntroEnd, double? CreditsStart) Segments(string db, string itemId)
    {
        using var c = Open(db);
        using var cmd = c.CreateCommand();
        // MediaSegmentType: Outro = 4, Intro = 5
        cmd.CommandText = """
            select (select max(EndTicks) from MediaSegments where upper(ItemId) = upper($id) and Type = 5),
                   (select min(StartTicks) from MediaSegments where upper(ItemId) = upper($id) and Type = 4)
            """;
        cmd.Parameters.AddWithValue("$id", itemId);
        using var r = cmd.ExecuteReader();
        r.Read();
        double? Sec(int i) => r.IsDBNull(i) ? null : r.GetInt64(i) / 10_000_000.0;
        return (Sec(0), Sec(1));
    }

    private static SqliteConnection Open(string db)
    {
        var c = new SqliteConnection($"Data Source={db};Mode=ReadOnly");
        c.Open();
        return c;
    }
}
