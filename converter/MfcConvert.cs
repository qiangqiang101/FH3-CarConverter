// ManufacturerColors.bin (bundle with one ManufacturerColorsBlob): FH2/FM5 write it at bundle/blob
// version 1.0, FH3 at 1.1 (two extra bytes per colour group); material paths are moved to FH3's library.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ForzaTools.Bundles;

static class MfcConvert
{
    public static Func<string, bool> ZipHas = _ => false;   // is a file of this name inside the car zip?

    public static byte[] Convert(byte[] data, List<string> log)
    {
        var bundle = new Bundle();
        bundle.Load(new MemoryStream(data));
        var bt = bundle.GetType();
        bt.GetProperty("VersionMajor")!.SetValue(bundle, System.Convert.ChangeType(1, bt.GetProperty("VersionMajor")!.PropertyType));
        bt.GetProperty("VersionMinor")!.SetValue(bundle, System.Convert.ChangeType(1, bt.GetProperty("VersionMinor")!.PropertyType));
        foreach (var blob in bundle.Blobs)
        {
            var t = blob.GetType();
            if (t.Name != "ManufacturerColorsBlob") continue;
            t.GetProperty("VersionMajor")!.SetValue(blob, System.Convert.ChangeType(1, t.GetProperty("VersionMajor")!.PropertyType));
            t.GetProperty("VersionMinor")!.SetValue(blob, System.Convert.ChangeType(1, t.GetProperty("VersionMinor")!.PropertyType));
            foreach (var g in (IEnumerable)t.GetProperty("Groups")!.GetValue(blob)!)
            {
                // Zone entries pointing at carpaint_livery are kept: FH3's own livery cars have them (mask 0x2
                // -> exterior_misc\carpaint_livery) and the slots keep their textures; without the entry the
                // decal panels have no paint under the decal and render as chrome.
                foreach (var e in (IEnumerable)g.GetType().GetProperty("Entries")!.GetValue(g)!)
                {
                    var p = e.GetType().GetProperty("Path")!;
                    string path = (string)p.GetValue(e)!;
                    string? best = MaterialMap.BestFor(path);
                    // FH3 gives every paint zone a real paint from carcolors (its own decal cars point zone 0x2,
                    // the decal panels, at carcolorslack and the like); FM5/FH2 packs name the generic carpaint
                    // or the livery shader there, which FH3 draws as bare reflective metal. Dark previews become
                    // FH3's black paint, others plain carpaint.
                    uint mask = System.Convert.ToUInt32(e.GetType().GetProperty("MaterialIndexMask")!.GetValue(e));
                    string baseName = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                    // A car-specific FM5 paint with no FH3 counterpart (the Sun Drop DW12's chevy28yellow) would be left
                    // pointing at a material FH3 does not have and draws black: it takes the nearest preset too.
                    // (A paint material that ships inside the zip, the DW12 #12's che_12_dw12_13_livery, is kept: it carries the real colour.)
                    if (baseName == "carpaint_livery" || baseName == "carpaint" || (best == null && !ZipHas(Path.GetFileName(path))))
                    {
                        var c = (System.Numerics.Vector3)e.GetType().GetProperty("PreviewColor")!.GetValue(e)!;
                        float lum = Math.Max(c.X, Math.Max(c.Y, c.Z));
                        // Dark zones take FH3 black; others the FH3 manufacturer preset nearest the FM5 preview
                        // colour (the DW12s: red body, white wings), so the car comes out in its livery colours
                        // instead of the generic grey carpaint.
                        var nearest = lum < 0.08f ? null : CarColors.Nearest(MaterialMap.Fh3Root, c);
                        best = lum < 0.08f ? MaterialMap.Best("black") ?? best : nearest?.path ?? MaterialMap.Best("carpaint") ?? best;
                    }
                    log.Add("    colour zone 0x" + System.Convert.ToUInt32(e.GetType().GetProperty("MaterialIndexMask")!.GetValue(e)).ToString("x") + " " + e.GetType().GetProperty("PreviewColor")!.GetValue(e) + " " + Path.GetFileName(path) + " -> " + (best == null ? "(unchanged)" : Path.GetFileName(best)));
                    if (best != null) p.SetValue(e, best);
                }
            }
        }
        using var m = new MemoryStream();
        bundle.SerializeConverted(m);
        return m.ToArray();
    }
}
