// FM5/FH2 livery decal slots name only the colour texture (<name>_diff_<guid>); the game found the matching
// opacity texture (<name>_opac_<guid>) by name. FH3's livery paint shader takes the opacity texture as a
// second parameter (0x66e53f62); without it the decal's transparent area is drawn opaque (white, which with
// the paint's gloss looks like chrome). This adds the parameter when a matching opacity texture exists.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ForzaTools.Bundles;

static class LiveryOpacity
{
    public const uint DiffuseHash = 0x10350bbc, OpacityHash = 0x66e53f62;
    static readonly Guid OpacityGuid = new("3cb2f5f8-898e-4998-8b01-205e6dbc8449");

    // Prefix of the opacity texture's file name for a colour texture path, or null if the name has no _diff part.
    public static string? OpacityPrefix(string diffusePath)
    {
        string name = Path.GetFileNameWithoutExtension(diffusePath);
        foreach (var marker in new[] { "_diffuse_", "_diff_", "_diffuse", "_diff" })
        {
            int at = name.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at > 0) return name.Substring(0, at) + "_opac";
        }
        return null;
    }

    // findOpacity: maps the colour texture's game path to the opacity texture's game path (copying the file
    // into the car where needed), or null when none exists.
    public static int Apply(Bundle bundle, Func<string, string?> findOpacity, List<string> log)
    {
        int added = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            bool livery = false; IList? parameters = null;
            foreach (var b in inner.Blobs)
            {
                if (b.GetType().GetProperty("Path")?.GetValue(b) is string path && path.EndsWith(@"\carpaint_livery.materialbin", StringComparison.OrdinalIgnoreCase)) livery = true;
                if (b.GetType().GetProperty("Parameters")?.GetValue(b) is IList list) parameters = list;
            }
            if (!livery || parameters == null) continue;
            object? diffuse = null, existing = null;
            foreach (var p in parameters)
            {
                uint hash = Convert.ToUInt32(p.GetType().GetProperty("NameHash")!.GetValue(p));
                if (hash == DiffuseHash) diffuse = p;
                if (hash == OpacityHash) existing = p;
            }
            if (diffuse == null) continue;
            var pt = diffuse.GetType();
            var value = pt.GetProperty("Value")!.GetValue(diffuse);
            var pathProp = value?.GetType().GetProperty("Path");
            string? diffusePath = value is string s ? s : pathProp?.GetValue(value)?.ToString();
            if (string.IsNullOrEmpty(diffusePath)) continue;
            string? opacityPath = findOpacity(diffusePath);
            if (opacityPath == null) { log.Add("    no opacity texture for " + Path.GetFileName(diffusePath)); continue; }
            if (existing != null) continue;
            if (existing != null)
            {
                // FM5's own _opac texture in this slot leaves the decal opaque white in FH3 (DW12 sponsor sheets);
                // FH3 wants its default here and takes the opacity from the colour texture's alpha.
                var ev = pt.GetProperty("Value")!.GetValue(existing);
                if (ev is string) pt.GetProperty("Value")!.SetValue(existing, opacityPath);
                else ev?.GetType().GetProperty("Path")?.SetValue(ev, opacityPath);
                added++;
                continue;
            }
            var p2 = Activator.CreateInstance(pt)!;
            pt.GetProperty("VersionMajor")!.SetValue(p2, (byte)3);
            pt.GetProperty("VersionMinor")!.SetValue(p2, (byte)0);
            pt.GetProperty("NameHash")!.SetValue(p2, OpacityHash);
            pt.GetProperty("Type")!.SetValue(p2, pt.GetProperty("Type")!.GetValue(diffuse));
            pt.GetProperty("Guid")!.SetValue(p2, OpacityGuid);
            object newValue;
            if (value is string) newValue = opacityPath;
            else { newValue = Activator.CreateInstance(value!.GetType())!; pathProp!.SetValue(newValue, opacityPath); }
            pt.GetProperty("Value")!.SetValue(p2, newValue);
            parameters.Add(p2);
            added++;
        }
        if (added > 0) log.Add($"    {added} livery opacity texture(s) linked");
        return added;
    }
}
