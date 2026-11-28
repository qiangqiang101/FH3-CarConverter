// FH3's manufacturer paint presets (media\cars\_library\Materials.zip, carcolors\*.materialbin, colour in
// parameter 0xc0cb2820, linear RGB) and the nearest one to a source paint zone's preview colour. FM5/FH2
// zone previews are sRGB-like 0..1 values, so they are linearised before matching.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ForzaTools.Bundles;

static class CarColors
{
    const uint ColorHash = 0xc0cb2820;
    static List<(string name, string path, System.Numerics.Vector3 rgb)>? presets;

    static void Load(string fh3Root)
    {
        if (presets != null) return;
        presets = new();
        string dir = Path.Combine(fh3Root, @"media\cars\_library");
        if (!Directory.Exists(dir)) return;
        foreach (var zip in Directory.GetFiles(dir, "Materials*.zip"))
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
                foreach (var e in archive.Entries)
                {
                    if (!e.FullName.Contains("carcolors/", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains(@"carcolors\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!e.FullName.EndsWith(".materialbin", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(e.FullName).ToLowerInvariant();
                    if (name.Contains("stripe") || name.Contains("donotuse")) continue;
                    try
                    {
                        using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m);
                        var bundle = new Bundle(); bundle.Load(new MemoryStream(m.ToArray()));
                        foreach (var b in bundle.Blobs)
                            if (b.GetType().GetProperty("Parameters")?.GetValue(b) is IList list)
                                foreach (var p in list)
                                    if (Convert.ToUInt32(p.GetType().GetProperty("NameHash")!.GetValue(p)) == ColorHash &&
                                        p.GetType().GetProperty("Value")!.GetValue(p) is System.Numerics.Vector4 c)
                                    {
                                        presets.Add((name, @"Game:\Media\cars\_library\materials\" + e.FullName.Replace('/', '\\'), new System.Numerics.Vector3(c.X, c.Y, c.Z)));
                                        goto next;
                                    }
                    }
                    catch { }
                next:;
                }
    }

    static float Linear(float srgb) => MathF.Pow(Math.Clamp(srgb, 0f, 1f), 2.2f);

    // The preset whose linear colour is closest to the zone's preview colour; null without presets.
    public static (string name, string path)? Nearest(string fh3Root, System.Numerics.Vector3 preview)
    {
        Load(fh3Root);
        if (presets!.Count == 0) return null;
        var target = new System.Numerics.Vector3(Linear(preview.X), Linear(preview.Y), Linear(preview.Z));
        var best = presets.OrderBy(p => System.Numerics.Vector3.DistanceSquared(p.rgb, target)).First();
        return (best.name, best.path);
    }
}
