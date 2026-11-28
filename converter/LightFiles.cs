// FH3 cars carry Lights.bin (light models + light points per channel) and LightPresets.bin. FM5 zips that lack them
// (the DW12s of the Formula pack) get the open-wheel centre rain light taken from the converted Lotus E21: one entry
// that points at the car's own taillightC model, channel 69 like the E21, Indy Lights, USF2000 and Formula E.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

static class LightFiles
{
    static byte[] Resource(string name)
    {
        // assets are linked as embedded resources named after the file
        using var s = typeof(LightFiles).Assembly.GetManifestResourceStream(name)!;
        using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
    }

    public static void Add(ZipArchive result, ZipArchive src, string carName)
    {
        if (src.Entries.Any(e => e.FullName.Equals("Lights.bin", StringComparison.OrdinalIgnoreCase))) return;
        var light = src.Entries.FirstOrDefault(e => e.FullName.EndsWith("/taillightC_a.modelbin", StringComparison.OrdinalIgnoreCase));
        if (light == null) return;
        byte[] tmpl = Resource("Lights_E21.bin");
        // header (12) + one entry: u32 length, path, u16 flags, then the payload
        int oldLen = BitConverter.ToInt32(tmpl, 12);
        int payloadAt = 12 + 4 + oldLen + 2;
        char bs = (char)92;
        string path = (@"game:\media\cars\" + carName + bs + light.FullName.Replace('/', bs)).ToLowerInvariant();
        byte[] p = Encoding.ASCII.GetBytes(path);
        using var o = new MemoryStream();
        o.Write(tmpl, 0, 12);
        o.Write(BitConverter.GetBytes(p.Length), 0, 4);
        o.Write(p, 0, p.Length);
        o.Write(tmpl, 12 + 4 + oldLen, 2);
        o.Write(tmpl, payloadAt, tmpl.Length - payloadAt);
        var e1 = result.CreateEntry("Lights.bin", CompressionLevel.Optimal);
        using (var s = e1.Open()) s.Write(o.ToArray(), 0, (int)o.Length);
        byte[] presets = Resource("LightPresets_E21.bin");
        var e2 = result.CreateEntry("LightPresets.bin", CompressionLevel.Optimal);
        using (var s = e2.Open()) s.Write(presets, 0, presets.Length);
        Console.WriteLine("  Lights.bin / LightPresets.bin added from the E21 rain light for " + light.FullName);
    }
}
