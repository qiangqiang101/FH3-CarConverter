// Shader parameter GUIDs: FH3's parameters (v3) carry a GUID that is the same for a given NameHash across
// cars. A table is learnt from FH3 car zips; converted (v2) parameters get v3 + that GUID, and parameters
// FH3 never uses are dropped.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ForzaTools.Bundles;

static class ParamGuids
{
    public static Dictionary<uint, Guid> Table = new();

    static IEnumerable<object> Parameters(Bundle bundle)
    {
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is Bundle inner)
                foreach (var p in Parameters(inner)) yield return p;
            if (blob.GetType().GetProperty("Parameters")?.GetValue(blob) is IEnumerable parameters)
                foreach (var p in parameters) yield return p;
        }
    }

    public static void Learn(string carsDir, string tableFile, int maxCars)
    {
        var votes = new Dictionary<uint, Dictionary<Guid, int>>();
        int cars = 0;
        foreach (var zip in Directory.GetFiles(carsDir, "*.zip").OrderBy(f => f))
        {
            if (cars++ >= maxCars) break;
            using var archive = ZipFile.OpenRead(zip);
            foreach (var entry in archive.Entries)
            {
                if (!entry.Name.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var s = entry.Open();
                    using var m = new MemoryStream();
                    s.CopyTo(m);
                    m.Position = 0;
                    var bundle = new Bundle();
                    bundle.Load(m);
                    foreach (var p in Parameters(bundle))
                    {
                        var t = p.GetType();
                        if ((byte)t.GetProperty("VersionMajor")!.GetValue(p)! < 3) continue;
                        uint hash = (uint)t.GetProperty("NameHash")!.GetValue(p)!;
                        var guid = (Guid)t.GetProperty("Guid")!.GetValue(p)!;
                        if (!votes.TryGetValue(hash, out var v)) votes[hash] = v = new Dictionary<Guid, int>();
                        v[guid] = v.GetValueOrDefault(guid) + 1;
                    }
                }
                catch (Exception) { }
            }
        }
        var lines = new List<string>();
        foreach (var (hash, v) in votes.OrderBy(kv => kv.Key))
        {
            var best = v.OrderByDescending(kv => kv.Value).First();
            lines.Add($"{hash:x8} {best.Key} {best.Value} {v.Count}");
        }
        File.WriteAllLines(tableFile, lines);
        Console.WriteLine($"learnt {votes.Count} parameter GUIDs from {Math.Min(cars, maxCars)} cars; {votes.Count(kv => kv.Value.Count > 1)} with more than one GUID");
    }

    public static void LoadTable(string tableFile)
    {
        foreach (var line in File.ReadAllLines(tableFile))
        {
            var parts = line.Split(' ');
            Table[Convert.ToUInt32(parts[0], 16)] = Guid.Parse(parts[1]);
        }
    }

    // Returns (upgraded, dropped).
    public static (int, int) Upgrade(Bundle bundle)
    {
        int upgraded = 0, dropped = 0;
        foreach (var blob in AllBlobs(bundle))
        {
            if (blob.GetType().GetProperty("Parameters")?.GetValue(blob) is not IList parameters) continue;
            for (int i = parameters.Count - 1; i >= 0; i--)
            {
                var p = parameters[i]!;
                var t = p.GetType();
                if ((byte)t.GetProperty("VersionMajor")!.GetValue(p)! >= 3) continue;
                uint hash = (uint)t.GetProperty("NameHash")!.GetValue(p)!;
                if (Table.TryGetValue(hash, out var guid))
                {
                    t.GetProperty("VersionMajor")!.SetValue(p, (byte)3);
                    t.GetProperty("VersionMinor")!.SetValue(p, (byte)0);
                    t.GetProperty("Guid")!.SetValue(p, guid);
                    upgraded++;
                }
                else { parameters.RemoveAt(i); dropped++; }
            }
        }
        return (upgraded, dropped);
    }

    static IEnumerable<object> AllBlobs(Bundle bundle)
    {
        foreach (var blob in bundle.Blobs)
        {
            yield return blob;
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is Bundle inner)
                foreach (var b in AllBlobs(inner)) yield return b;
        }
    }
}
