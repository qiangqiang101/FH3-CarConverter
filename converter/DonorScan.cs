// Driver donor table: for every FH3 car with male/female driver animations, the Hips position of its
// default/male/female idle and the steering wheel pivot of its skeleton. The converter picks, for a source
// car, the FH3 car whose seat-to-wheel geometry is closest, so the borrowed arms reach the wheel.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;

static class DonorScan
{
    public class Entry
    {
        public string Car = "";
        public Vector3 HipsDefault, HipsMale, HipsFemale, Spindle;
    }

    // Builds driver_donors.txt next to the sources: car hipsDefault hipsMale hipsFemale spindle (x y z each).
    public static void Build(string fh3Root, string output)
    {
        string temp = Path.Combine(Path.GetTempPath(), "fh3cars_donors");
        Directory.CreateDirectory(temp);
        var lines = new List<string>();
        foreach (var zipPath in Directory.GetFiles(Path.Combine(fh3Root, "media", "cars"), "*.zip").OrderBy(z => z))
        {
            string car = Path.GetFileNameWithoutExtension(zipPath);
            try
            {
                using var zip = ZipFile.OpenRead(zipPath);
                var male = Find(zip, "scene/drivers/male/idle.gr2");
                var female = Find(zip, "scene/drivers/female/idle.gr2");
                var def = Find(zip, "scene/drivers/default/idle.gr2");
                var skeleton = Find(zip, "scene/" + car.ToLowerInvariant() + "_skeleton.modelbin");
                if (male == null || female == null || def == null || skeleton == null) continue;
                float[]? hm = Hips(male, temp), hf = Hips(female, temp), hd = Hips(def, temp);
                using var s = skeleton.Open(); using var m = new MemoryStream(); s.CopyTo(m);
                var spindle = SkeletonMatrices.Matrix(m.ToArray(), "boneSteeringWheelSpindle");
                if (hm == null || hf == null || hd == null || spindle == null) continue;
                var p = spindle.Value;
                lines.Add(string.Join(" ", new[] { car }.Concat(new[] { hd, hm, hf, new[] { p.M41, p.M42, p.M43 } }.SelectMany(v => v.Select(x => x.ToString("0.####", CultureInfo.InvariantCulture))))));
                Console.WriteLine("  " + lines[^1]);
            }
            catch (Exception e) { Console.WriteLine("  " + car + ": " + e.Message); }
        }
        File.WriteAllLines(output, lines);
        Console.WriteLine(lines.Count + " donors written to " + output);
    }

    static ZipArchiveEntry? Find(ZipArchive zip, string lowerPath) => zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').ToLowerInvariant() == lowerPath);

    static float[]? Hips(ZipArchiveEntry entry, string temp)
    {
        string path = Path.Combine(temp, "idle_" + Guid.NewGuid().ToString("N") + ".gr2");
        entry.ExtractToFile(path, true);
        try { return GrannyRetarget.HipsPosition(path); }
        finally { try { File.Delete(path); } catch { } }
    }

    static List<Entry>? table;

    public static List<Entry> Table()
    {
        if (table != null) return table;
        table = new List<Entry>();
        string? text = null;
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "driver_donors.txt"), Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "driver_donors.txt") })
            if (File.Exists(candidate)) { text = File.ReadAllText(candidate); break; }
        if (text == null)
        {
            using var resource = typeof(DonorScan).Assembly.GetManifestResourceStream("driver_donors.txt");
            if (resource != null) using (var reader = new StreamReader(resource)) text = reader.ReadToEnd();
        }
        if (text == null) return table;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split(' ');
            if (parts.Length < 13) continue;
            var v = parts.Skip(1).Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            table.Add(new Entry { Car = parts[0], HipsDefault = new Vector3(v[0], v[1], v[2]), HipsMale = new Vector3(v[3], v[4], v[5]), HipsFemale = new Vector3(v[6], v[7], v[8]), Spindle = new Vector3(v[9], v[10], v[11]) });
        }
        return table;
    }

    // The donor whose wheel position relative to the (male-rig) hips is closest to the source car's.
    // sourceHipsDefault: the source's default-rig Hips; sourceSpindle: its wheel pivot.
    public static Entry? Best(Vector3 sourceHipsDefault, Vector3 sourceSpindle, out float distance)
    {
        Entry? best = null; distance = float.MaxValue;
        foreach (var d in Table())
        {
            // The source's hips in male-rig terms, using this donor's own default-to-male offset.
            var sourceHipsMale = sourceHipsDefault + (d.HipsMale - d.HipsDefault);
            var wanted = sourceSpindle - sourceHipsMale;
            var have = d.Spindle - d.HipsMale;
            float score = Vector3.Distance(wanted, have);
            if (score < distance) { distance = score; best = d; }
        }
        return best;
    }
}
