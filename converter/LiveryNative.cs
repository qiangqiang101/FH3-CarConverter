// FH3's own full-colour decal slots (the race-car sponsor sheets) are a carpaint_livery material with ONE parameter,
// the colour texture 0x10350bbc, and the stock instance data. FH3's default decal shader blends the texture's own
// alpha. The switch set this converter adds to textured slots (7169ac81, ff73057f, 14a502 ...) turns the alpha off
// and leaves the transparent texels visible as boxes. Slots with a colour texture and no FM5 mask therefore get the
// whole material instance of an FH3 car's plain texture slot, keeping only their own texture.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using ForzaTools.Bundles;

static class LiveryNative
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const uint DiffuseHash = 0x10350bbc, OpacityHash = 0x66e53f62;
    static (byte[] data, object[] hashes)? template;

    static object? Get(object o, string n) => o.GetType().GetProperty(n, Any)?.GetValue(o);
    static string? PathOf(object? v) => v is string s ? s : v?.GetType().GetProperty("Path")?.GetValue(v)?.ToString();
    static uint Hash(object p) => Convert.ToUInt32(Get(p, "NameHash"));
    static bool IsLivery(Bundle inner) => inner.Blobs.Any(b => PathOf(Get(b, "Path")) is string p && p.EndsWith(@"\carpaint_livery.materialbin", StringComparison.OrdinalIgnoreCase));

    static void LoadTemplate(string fh3Root, List<string> log)
    {
        if (template != null) return;
        string zip = Path.Combine(fh3Root, "media", "cars", "BMW_55_Z4GTE_14.zip");
        if (!File.Exists(zip)) { log.Add("    native livery slot: template car not found"); return; }
        using var archive = ZipFile.OpenRead(zip);
        var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("wingMirrorLLivery_a.modelbin", StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;
        using var s = entry.Open(); using var m = new MemoryStream(); s.CopyTo(m);
        var bundle = new Bundle(); bundle.Load(new MemoryStream(m.ToArray()));
        foreach (var blob in bundle.Blobs)
        {
            if (Get(blob, "Bundle") is not Bundle inner || !IsLivery(inner)) continue;
            var pblob = inner.Blobs.FirstOrDefault(b => b.GetType().GetProperty("Parameters") != null);
            if (pblob == null || ((IList)Get(pblob, "Parameters")!).Count != 1) continue;   // the plain one-texture slot
            var data = Get(blob, "CustomBlobData") as byte[];
            if (data == null) continue;
            template = ((byte[])data.Clone(), new[] { Get(pblob, "Unk1")!, Get(pblob, "Unk2")!, Get(pblob, "Unk3")! });
            break;
        }
        log.Add("    native livery slot: FH3 template " + (template != null ? "read" : "not found"));
    }

    public static int Apply(Bundle bundle, string fh3Root, List<string> log)
    {
        LoadTemplate(fh3Root, log);
        if (template == null) return 0;
        int n = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (Get(blob, "Bundle") is not Bundle inner || !IsLivery(inner)) continue;
            var pblob = inner.Blobs.FirstOrDefault(b => b.GetType().GetProperty("Parameters") != null);
            if (pblob == null) continue;
            var parameters = (IList)Get(pblob, "Parameters")!;
            var diffuse = parameters.Cast<object>().FirstOrDefault(p => Hash(p) == DiffuseHash);
            if (diffuse == null) continue;
            var opacity = parameters.Cast<object>().FirstOrDefault(p => Hash(p) == OpacityHash);
            string? op = opacity == null ? null : PathOf(Get(opacity, "Value"));
            if (op != null && op.Contains("_opac", StringComparison.OrdinalIgnoreCase)) continue;   // real FM5 mask: mask layout
            string? tex = PathOf(Get(diffuse, "Value"));
            if (tex != null && tex.Contains(@"\converted\fill_", StringComparison.OrdinalIgnoreCase)) continue;   // flat fills keep their layout
            parameters.Clear(); parameters.Add(diffuse);
            blob.GetType().GetProperty("CustomBlobData", Any)!.GetSetMethod(true)!.Invoke(blob, new object[] { template.Value.data.Clone() });
            string[] names = { "Unk1", "Unk2", "Unk3" };
            for (int i = 0; i < 3; i++) pblob.GetType().GetProperty(names[i])!.GetSetMethod(true)!.Invoke(pblob, new[] { template.Value.hashes[i] });
            n++;
        }
        if (n > 0) log.Add($"    native livery slot: {n} colour-sheet slot(s) set to FH3's plain texture decal");
        return n;
    }
}
