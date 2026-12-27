using System.Data.Odbc;

namespace ProjectMER.Performance;

// Runs exclusively on a worker. Only immutable samples cross the Unity boundary.
internal sealed class CostDatabase(string instance, string build)
{
    internal readonly struct Sample(string name, int count, double meanUs)
    {
        internal readonly string Name = name;
        internal readonly int Count = count;
        internal readonly double MeanUs = meanUs;
    }

    private OdbcConnection Open()
    {
        var options = new OdbcConnectionStringBuilder
        {
            Driver = "ODBC Driver 18 for SQL Server",
            ["Server"] = instance, ["Database"] = "HMERPerformance",
            ["Trusted_Connection"] = "Yes", ["Encrypt"] = "Optional"
        };
        var connection = new OdbcConnection(options.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    internal List<Sample> Load()
    {
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandTimeout = 5;
        query.CommandText = "SELECT TOP (512) Prefab, MeanUs FROM dbo.PrefabCost WHERE BuildId=? AND Samples>=3 ORDER BY UpdatedUtc DESC";
        query.Parameters.Add("build", OdbcType.VarChar, 80).Value = build;
        using var rows = query.ExecuteReader();
        var result = new List<Sample>();
        while (rows.Read()) result.Add(new Sample(rows.GetString(0), 0, rows.GetDouble(1)));
        return result;
    }

    internal List<(string Name, double Blocks, double Ms, bool Prior, long Samples, double Merged)> History()
    {
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandTimeout = 5;
        // Compare only builds for this game version, preferring a previous plugin build.
        query.CommandText = "SELECT TOP (1024) Schematic, Blocks*1.0/Samples, MeanMs, BuildId, Samples, MergedVisuals*1.0/Samples " +
            "FROM dbo.SchematicCost WHERE LEFT(BuildId,32)=? AND Samples>=3 AND Blocks>0 " +
            "AND UpdatedUtc>=DATEADD(day,-30,SYSUTCDATETIME()) ORDER BY UpdatedUtc DESC";
        query.Parameters.Add("game", OdbcType.VarChar, 32).Value = build.Substring(0, 32);
        using var rows = query.ExecuteReader();
        var result = new List<(string, double, double, bool, long, double)>();
        while (rows.Read()) result.Add((rows.GetString(0), Convert.ToDouble(rows.GetValue(1)),
            rows.GetDouble(2), rows.GetString(3) != build, Convert.ToInt64(rows.GetValue(4)), Convert.ToDouble(rows.GetValue(5))));
        return result;
    }

    internal List<string> Frequent()
    {
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandTimeout = 5;
        query.CommandText = "SELECT TOP (32) Schematic FROM dbo.SchematicCost " +
            "WHERE UpdatedUtc >= DATEADD(day,-30,SYSUTCDATETIME()) GROUP BY Schematic " +
            "HAVING SUM(Samples)>=2 ORDER BY SUM(Samples) DESC, MAX(UpdatedUtc) DESC";
        using var rows = query.ExecuteReader();
        var result = new List<string>();
        while (rows.Read()) result.Add(rows.GetString(0));
        return result;
    }

    internal readonly record struct Model(long Count, long Blocks, long Auto, long Merged, long Hits, double TotalMs)
    {
        internal Model Plus(Model b) => new(Count + b.Count, Blocks + b.Blocks, Auto + b.Auto,
            Merged + b.Merged, Hits + b.Hits, TotalMs + b.TotalMs);
    }

    internal void Save(List<Sample> samples, Dictionary<string, Model> models)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var query = db.CreateCommand();
        query.Transaction = transaction;
        query.CommandTimeout = 5;
        query.CommandText = "EXEC dbo.SavePrefabCost ?, ?, ?, ?";
        query.Parameters.Add("build", OdbcType.VarChar, 80).Value = build;
        var name = query.Parameters.Add("name", OdbcType.NVarChar, 180);
        var count = query.Parameters.Add("count", OdbcType.Int);
        var mean = query.Parameters.Add("mean", OdbcType.Double);
        foreach (var sample in samples)
        {
            name.Value = sample.Name;
            count.Value = sample.Count;
            mean.Value = sample.MeanUs;
            query.ExecuteNonQuery();
        }
        query.Parameters.Clear();
        query.CommandText = "EXEC dbo.SaveSchematicCost ?, ?, ?, ?, ?, ?, ?, ?";
        query.Parameters.Add("build", OdbcType.VarChar, 80).Value = build;
        name = query.Parameters.Add("name", OdbcType.NVarChar, 180);
        count = query.Parameters.Add("count", OdbcType.BigInt);
        var blocks = query.Parameters.Add("blocks", OdbcType.BigInt);
        var auto = query.Parameters.Add("auto", OdbcType.BigInt);
        var merged = query.Parameters.Add("merged", OdbcType.BigInt);
        var hits = query.Parameters.Add("hits", OdbcType.BigInt);
        mean = query.Parameters.Add("mean", OdbcType.Double);
        foreach (var (key, model) in models)
        {
            name.Value = key;
            count.Value = model.Count;
            blocks.Value = model.Blocks;
            auto.Value = model.Auto;
            merged.Value = model.Merged;
            hits.Value = model.Hits;
            mean.Value = model.TotalMs / model.Count;
            query.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
