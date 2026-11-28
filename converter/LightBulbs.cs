// FM5 bulb materials (gls_ledbulb_*) have no FH3 counterpart that responds to the light controls, so the converter
// mapped them to FH3's "donotuse" copies. FH3's own tail lights use exterior_litglass\gls_lightbulb with the light
// channel Int 70 and a red colour. This copies that whole material instance from an FH3 car onto the bulb slots of
// tail light models.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using ForzaTools.Bundles;

static class LightBulbs
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static (byte[] data, object param, object[] hashes)? template;

    static bool IsPath(object b, Func<string, bool> test) =>
        b.GetType().GetProperty("Path")?.GetValue(b) is string p && test(p);

    static void LoadTemplate(string fh3Root, List<string> log)
    {
        if (template != null) return;
        byte[] model;
        using (var rs = typeof(LightBulbs).Assembly.GetManifestResourceStream("Taillight_E21.modelbin")!)
        using (var ms = new MemoryStream()) { rs.CopyTo(ms); model = ms.ToArray(); }
        var bundle = new Bundle(); bundle.Load(new MemoryStream(model));
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            if (!inner.Blobs.Any(b => IsPath(b, p => p.EndsWith(@"\lights_smooth_solidlight.materialbin", StringComparison.OrdinalIgnoreCase)))) continue;
            var paramBlob = inner.Blobs.FirstOrDefault(b => b.GetType().GetProperty("Parameters") != null);
            if (paramBlob == null) continue;
            var list = (IList)paramBlob.GetType().GetProperty("Parameters")!.GetValue(paramBlob)!;
            templatePath = (string)inner.Blobs.First(b => IsPath(b, p => p.EndsWith(@"\lights_smooth_solidlight.materialbin", StringComparison.OrdinalIgnoreCase))).GetType().GetProperty("Path")!.GetValue(inner.Blobs.First(b => IsPath(b, p => p.EndsWith(@"\lights_smooth_solidlight.materialbin", StringComparison.OrdinalIgnoreCase))))!;
            var data = blob.GetType().GetProperty("CustomBlobData", Any)?.GetValue(blob) as byte[];
            if (data == null) continue;
            var pt = paramBlob.GetType();
            template = ((byte[])data.Clone(), list[0]!, new[] { pt.GetProperty("Unk1")!.GetValue(paramBlob)!, pt.GetProperty("Unk2")!.GetValue(paramBlob)!, pt.GetProperty("Unk3")!.GetValue(paramBlob)! });
            // keep every parameter of the template instance
            templateParams = list.Cast<object>().ToList();
            break;
        }
        log.Add("    tail light bulb: FH3 template " + (template != null ? "read" : "not found"));
    }
    static List<object> templateParams = new();
    static string templatePath = "";

    public static int Apply(Bundle bundle, string entryName, string fh3Root, List<string> log)
    {
        if (!entryName.Contains("taillight", StringComparison.OrdinalIgnoreCase)) return 0;
        LoadTemplate(fh3Root, log);
        if (template == null) return 0;
        int n = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            var resource = inner.Blobs.FirstOrDefault(b => IsPath(b, p => p.IndexOf("gls_ledbulb", StringComparison.OrdinalIgnoreCase) >= 0 || p.IndexOf("gls_lightbulb", StringComparison.OrdinalIgnoreCase) >= 0));
            if (resource == null) continue;
            var paramBlob = inner.Blobs.FirstOrDefault(b => b.GetType().GetProperty("Parameters") != null);
            if (paramBlob == null) continue;
            resource.GetType().GetProperty("Path")!.SetValue(resource, templatePath);
            blob.GetType().GetProperty("CustomBlobData", Any)!.GetSetMethod(true)!.Invoke(blob, new object[] { template.Value.data.Clone() });
            var pt = paramBlob.GetType();
            var list = (IList)pt.GetProperty("Parameters")!.GetValue(paramBlob)!;
            list.Clear(); foreach (var p in templateParams) list.Add(p);
            string[] names = { "Unk1", "Unk2", "Unk3" };
            for (int i = 0; i < 3; i++) pt.GetProperty(names[i])!.GetSetMethod(true)!.Invoke(paramBlob, new[] { template.Value.hashes[i] });
            n++;
        }
        if (n > 0) log.Add($"    tail light bulb: {n} slot(s) set to the FH3 rain light material");
        return n;
    }
}
