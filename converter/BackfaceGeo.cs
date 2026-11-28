// specificuse\backfacinggeo is a helper material (wheel and axle cylinders, cockpit backfaces). FH3 flags those
// meshes transparent + alpha-to-coverage; FM5 flags them opaque, so FH3 draws them as solid black cylinders.
// This gives them FH3's flags.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ForzaTools.Bundles;

static class BackfaceGeo
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    static bool Set(object o, string name, bool value)
    {
        var m = o.GetType().GetProperty(name, Any)?.GetSetMethod(true);
        if (m == null) return false;
        m.Invoke(o, new object[] { value });
        return true;
    }

    static object? Prop(object o, string n) => o.GetType().GetProperty(n, Any)?.GetValue(o);
    static void SetProp(object o, string n, object v) => o.GetType().GetProperty(n, Any)!.GetSetMethod(true)!.Invoke(o, new[] { v });

    // A wheel material FH3 cannot draw (the Formula Ford's car-specific <car>_livery paint, the DW12 wheel covers' converted
    // chrome_alpha / blackchrome_embossedalpha, whose alpha shader discards everything) takes over a FH3 wheel paint that the
    // same model already carries (path, instance data, parameters), so the rim face is drawn in it.
    static void RetargetWheelMaterial(Bundle bundle, List<string> log, Func<string, bool> unresolved, string[] donorNames, string label)
    {
        object? donorBlob = null; Bundle? donor = null;
        foreach (var name in donorNames)
        {
            foreach (var blob in bundle.Blobs)
            {
                if (blob.GetType().Name != "MaterialBlob" || Prop(blob, "Bundle") is not Bundle inner) continue;
                if (inner.Blobs.Any(b => Prop(b, "Path") is string p && p.IndexOf(@"\wheelmaterials\" + name, StringComparison.OrdinalIgnoreCase) >= 0)) { donor = inner; donorBlob = blob; break; }
            }
            if (donor != null) break;
        }
        if (donor == null || donorBlob == null) return;
        var dPath = donor.Blobs.First(b => Prop(b, "Path") is string);
        var dParam = donor.Blobs.First(b => b.GetType().GetProperty("Parameters") != null);
        int n = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().Name != "MaterialBlob" || ReferenceEquals(blob, donorBlob) || Prop(blob, "Bundle") is not Bundle inner) continue;
            var res = inner.Blobs.FirstOrDefault(b => Prop(b, "Path") is string p && unresolved(p));
            if (res == null) continue;
            var pb = inner.Blobs.FirstOrDefault(b => b.GetType().GetProperty("Parameters") != null);
            if (pb == null) continue;
            SetProp(res, "Path", Prop(dPath, "Path")!);
            SetProp(blob, "CustomBlobData", ((byte[])Prop(donorBlob, "CustomBlobData")!).Clone());
            var list = (System.Collections.IList)Prop(pb, "Parameters")!; list.Clear();
            foreach (var p in (System.Collections.IList)Prop(dParam, "Parameters")!) list.Add(p);
            foreach (var u in new[] { "Unk1", "Unk2", "Unk3" }) SetProp(pb, u, Prop(dParam, u)!);
            n++;
        }
        if (n > 0) log.Add($"    wheel {label}: {n} slot(s) given the FH3 wheel paint");
    }

    static void LiveryWheelPaint(Bundle bundle, List<string> log)
    {
        RetargetWheelMaterial(bundle, log,
            p => p.IndexOf(@"\materialsasematerials\", StringComparison.OrdinalIgnoreCase) >= 0 && p.EndsWith("_livery.materialbin", StringComparison.OrdinalIgnoreCase),
            new[] { "metalicpaint_lightsilver" }, "livery paint");
        RetargetWheelMaterial(bundle, log,
            p => p.IndexOf(@"\converted\", StringComparison.OrdinalIgnoreCase) >= 0 && p.IndexOf("blackchrome", StringComparison.OrdinalIgnoreCase) >= 0,
            new[] { "paint_glossblack", "paint_matteblack" }, "black chrome cover");
        RetargetWheelMaterial(bundle, log,
            p => p.IndexOf(@"\converted\", StringComparison.OrdinalIgnoreCase) >= 0 && p.IndexOf("chrome_alpha", StringComparison.OrdinalIgnoreCase) >= 0,
            new[] { "aluminum_polishedsatin", "metalicpaint_lightgrey" }, "chrome cover");
    }

    public static int Apply(Bundle bundle, List<string> log, string entryName = "")
    {
        var helper = new HashSet<int>();
        var blur = new HashSet<int>();
        var alphaCut = new HashSet<int>();
        bool wheel = entryName.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) >= 0;
        int index = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().Name != "MaterialBlob") continue;
            // Wheel faces cut out of an alpha texture (the DW12 wheel covers, converted\*alpha*) are flagged transparent
            // by FM5; the converted shader's tint has alpha 0, so FH3's transparent pass draws nothing: the rim is invisible.
            if (wheel && blob.GetType().GetProperty("Bundle")?.GetValue(blob) is Bundle inner3 &&
                inner3.Blobs.Any(b => b.GetType().GetProperty("Path")?.GetValue(b) is string p && p.IndexOf(@"\converted\", StringComparison.OrdinalIgnoreCase) >= 0 && p.IndexOf("alpha", StringComparison.OrdinalIgnoreCase) >= 0))
                alphaCut.Add(index);
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is Bundle inner &&
                inner.Blobs.Any(b => b.GetType().GetProperty("Path")?.GetValue(b) is string p && p.EndsWith(@"\backfacinggeo.materialbin", StringComparison.OrdinalIgnoreCase)))
                helper.Add(index);
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is Bundle inner2 &&
                inner2.Blobs.Any(b => b.GetType().GetProperty("Path")?.GetValue(b) is string p && p.EndsWith(@"\wheel_blur.materialbin", StringComparison.OrdinalIgnoreCase)))
                blur.Add(index);
            index++;
        }
        if (wheel) LiveryWheelPaint(bundle, log);
        if (helper.Count == 0 && blur.Count == 0 && alphaCut.Count == 0) return 0;
        int n = 0; bool ok = true;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().Name != "MeshBlob") continue;
            int id = Convert.ToInt32(blob.GetType().GetProperty("MaterialId", Any)?.GetValue(blob) ?? -1);
            if (blur.Contains(id) && (Convert.ToBoolean(blob.GetType().GetProperty("IsTransparent", Any)?.GetValue(blob) ?? true) ||
                 (Convert.ToBoolean(blob.GetType().GetProperty("IsOpaque", Any)?.GetValue(blob) ?? true) && Convert.ToInt32(blob.GetType().GetProperty("PrimCount", Any)?.GetValue(blob) ?? 0) < 1000)))
            { Set(blob, "IsOpaque", false); Set(blob, "IsTransparent", false); Set(blob, "LOD_LOD0", false); log.Add("    wheel_blur mesh hidden"); continue; }
            if (alphaCut.Contains(id) && Convert.ToBoolean(blob.GetType().GetProperty("IsTransparent", Any)?.GetValue(blob) ?? false))
            { Set(blob, "IsOpaque", true); Set(blob, "IsTransparent", false); log.Add("    wheel face with alpha material drawn opaque"); continue; }
            if (!helper.Contains(id)) continue;
            ok &= Set(blob, "IsOpaque", false);
            ok &= Set(blob, "IsTransparent", true);
            ok &= Set(blob, "IsAlphaToCoverage", true);
            n++;
        }
        if (n > 0) log.Add($"    backfacinggeo: {n} helper mesh(es) flagged transparent like FH3's" + (ok ? "" : " (some flags not settable)"));
        return n;
    }
}
