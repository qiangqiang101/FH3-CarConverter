// Material choice for FH3: same-name FH3 library materials are preferred from real folders (not the
// ambient-bake or donotuse sets); source materials FH3 lacks are replaced by a similar FH3 material.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ForzaTechStudio.Services;
using ForzaTools.Bundles;

static class MaterialMap
{
    static readonly string[] Preferred = {
        @"exterior_metal\", @"exterior_misc\", @"exterior_plastic\", @"exterior_glass\", @"wheelmaterials\", @"screws\",
        @"brakes\", @"exterior_lights\", @"interior_metal\", @"interior_misc\", @"interior_plastic\", @"interior_glass\", @"interior_fabric\",
        @"interior_leather\", @"interior_screws\", @"specificuse\", @"carcolors\", @"mfr_emblems\", @"amw_badges\",
    };
    static readonly string[] Avoid = { @"ambrake\", @"donotuse\", @"z_", @"pg_" };

    // Parameter renames per FH3 material (source NameHash -> FH3 NameHash); the GUID follows from the table.
    static readonly Dictionary<string, Dictionary<uint, uint>> ParameterRenames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["lights_smooth_solidlight"] = new Dictionary<uint, uint> { [0xc308c931] = 0x448306ea, [0x493073a0] = 0x19416cfe, [0x6f45c5f1] = 0xa7caf8dd },
    };

    static int RenameParameters(Bundle bundle, List<string> log)
    {
        int renamed = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            string? material = null;
            foreach (var b in inner.Blobs)
                if (b.GetType().GetProperty("Path")?.GetValue(b) is string path && path.EndsWith(".materialbin", StringComparison.OrdinalIgnoreCase)) material = Path.GetFileNameWithoutExtension(path);
            if (material == null || !ParameterRenames.TryGetValue(material, out var map)) continue;
            foreach (var b in inner.Blobs)
            {
                if (b.GetType().GetProperty("Parameters")?.GetValue(b) is not System.Collections.IEnumerable list) continue;
                foreach (var parameter in list)
                {
                    var prop = parameter.GetType().GetProperty("NameHash");
                    if (prop == null) continue;
                    uint hash = Convert.ToUInt32(prop.GetValue(parameter));
                    if (!map.TryGetValue(hash, out var target)) continue;
                    prop.SetValue(parameter, Convert.ChangeType(target, prop.PropertyType));
                    // FH3's light channel for brake/tail lamps is 69 (FM5's value selects something else).
                    if (target == 0x19416cfe)
                    {
                        var valueProp = parameter.GetType().GetProperty("Value") ?? parameter.GetType().GetProperty("IntValue");
                        if (valueProp != null && valueProp.CanWrite && (valueProp.PropertyType == typeof(int) || valueProp.PropertyType == typeof(object))) valueProp.SetValue(parameter, 69);
                        else log.Add("    (light channel value left as is: no writable int property; " + string.Join(",", parameter.GetType().GetProperties().Select(q => q.Name)) + ")");
                    }
                    renamed++;
                }
            }
        }
        if (renamed > 0) log.Add($"    {renamed} light parameter(s) renamed for FH3's solid light material");
        return renamed;
    }

    // Source (FH2/FM5) material -> similar FH3 material, by basename without extension.
    static readonly Dictionary<string, string> Substitutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aluminum_anodised_001"] = "aluminum_polishedsatin",
        ["blkpaint_lgl"] = "paint_glossblack_bump",
        ["coloredplastic_rgh_001"] = "plastic_smooth",
        ["lot_emblem_001"] = "lot_badge_002",
        ["metal_rgh_lgl"] = "metal_rgh",
        ["metalpainted_001"] = "painted_metal_smooth",
        ["metalpainted_alpha"] = "painted_metal_smooth",
        ["plastic_smooth_colored"] = "plastic_smooth",
        ["titanium_rgh_002"] = "titanium_brushed_001",
        ["lbk_led_001"] = "lights_smooth_solidlight",
        ["lbk_led_002"] = "lights_smooth_solidlight",
        ["titanium_rgh_001"] = "titanium_tarnished",
        ["titanium_tarnished_001"] = "titanium_tarnished",
        ["aluminum_anodisedalpha_001"] = "aluminum_polishedsatin",
        ["aluminum_alpha"] = "aluminum_polishedsatin",
        ["blkpaint"] = "paint_glossblack_bump",
        ["blkplastic_rgh_hgl"] = "plastic_rgh_hgl",
        ["blkplastic_hgl"] = "plastic_smooth",
        ["steelbraided"] = "metal_braided",
        ["magnesium_rgh_001"] = "aluminum_rgh",
        ["grillbackground_radiator_003"] = "metal_rgh",
        ["grillbackground_acradiator_001"] = "metal_rgh",
    };

    static Dictionary<string, List<string>>? byName;   // basename -> full game paths in FH3

    static void Index(string targetRoot)
    {
        if (byName != null) return;
        byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string dir = Path.Combine(targetRoot, @"media\cars\_library");
        foreach (var zip in Directory.GetFiles(dir, "Materials*.zip"))
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
                foreach (var e in archive.Entries)
                {
                    if (!e.FullName.EndsWith(".materialbin", StringComparison.OrdinalIgnoreCase)) continue;
                    string path = @"Game:\Media\cars\_library\materials\" + e.FullName.Replace('/', '\\');
                    string name = Path.GetFileNameWithoutExtension(e.FullName);
                    if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<string>();
                    list.Add(path);
                }
    }

    static int Rank(string path)
    {
        string rel = path.Substring(@"Game:\Media\cars\_library\materials\".Length);
        for (int i = 0; i < Preferred.Length; i++) if (rel.StartsWith(Preferred[i], StringComparison.OrdinalIgnoreCase)) return i;
        foreach (var a in Avoid) if (rel.StartsWith(a, StringComparison.OrdinalIgnoreCase) || rel.Contains(@"\" + a, StringComparison.OrdinalIgnoreCase)) return 1000;
        if (rel.Contains("donotuse", StringComparison.OrdinalIgnoreCase)) return 1000;   // interior_donotuse, exterior_donotuse
        return 500;
    }

    public static string? Best(string name) => byName!.TryGetValue(name, out var list) ? list.OrderBy(Rank).First() : null;

    // FH3 path for a source material path (same name, else the substitute table), or null when FH3 has none.
    public static string? BestFor(string sourcePath)
    {
        Index(Fh3Root);
        string name = Path.GetFileNameWithoutExtension(sourcePath);
        string? best = Best(name);
        if (best == null && Substitutes.TryGetValue(name, out var substitute)) best = Best(substitute);
        return best;
    }
    public static string Fh3Root = Environment.GetEnvironmentVariable("FH3_ROOT") ?? @"D:\Games\FH2\Opus_1.0.125.0_x64__8wekyb3d8bbwe\Mount";

    static readonly Regex MaterialPath = new(@"Game:\\Media\\[\x20-\x7e]{3,220}?\.materialbin", RegexOptions.IgnoreCase);

    // Remaps the bundle's material references; returns (remapped, unresolved) counts and fills `log`.
    public static (int remapped, int unresolved) Apply(Bundle bundle, PathConversionService paths, string targetRoot, List<string> log)
    {
        Index(targetRoot);
        using var m = new MemoryStream();
        bundle.SerializeConverted(m);
        string text = System.Text.Encoding.Latin1.GetString(m.ToArray());
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int unresolved = 0;
        foreach (Match match in MaterialPath.Matches(text))
        {
            string current = match.Value;
            if (mapping.ContainsKey(current)) continue;
            string name = Path.GetFileNameWithoutExtension(current);
            bool library = current.StartsWith(@"Game:\Media\cars\_library\", StringComparison.OrdinalIgnoreCase);
            string? best = Best(name);
            // A same-name match only in an avoided folder (donotuse, ambrake) loses to a listed substitute.
            if (Substitutes.TryGetValue(name, out var substitute) && (best == null || Rank(best) >= 1000)) best = Best(substitute) ?? best;
            if (best == null)
            {
                if (!library) { unresolved++; log.Add("    no FH3 material for " + current); }
                continue;
            }
            if (!string.Equals(best, current, StringComparison.OrdinalIgnoreCase)) mapping[current] = best;
        }
        if (mapping.Count > 0) paths.ApplyPathMappings(bundle, mapping);
        RenameParameters(bundle, log);
        // FH2 packs paint the body with carpaint_livery too; in FH3 only decal panels (with a livery texture)
        // use it, the paintable body uses carpaint, which takes the chosen colour.
        int painted = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            bool livery = false, texture = false, solid = false, coloured = false;
            foreach (var b in inner.Blobs)
            {
                if (b.GetType().GetProperty("Path")?.GetValue(b) is string path && path.EndsWith(@"\carpaint_livery.materialbin", StringComparison.OrdinalIgnoreCase)) livery = true;
                if (b.GetType().GetProperty("Parameters")?.GetValue(b) is System.Collections.IEnumerable list)
                    foreach (var parameter in list)
                    {
                        var pt = parameter.GetType();
                        if (pt.GetProperty("Type")?.GetValue(parameter)?.ToString() == "Texture2D") texture = true;
                        uint hash = Convert.ToUInt32(pt.GetProperty("NameHash")!.GetValue(parameter));
                        if (hash == 0x78004a9c && string.Equals(pt.GetProperty("Value")?.GetValue(parameter)?.ToString(), "True", StringComparison.OrdinalIgnoreCase)) solid = true;
                        if (hash == 0x14a502) coloured = true;
                    }
            }
            if (!livery || texture) continue;
            // FM5 solid colour fills (solid switch on, own colour: the DW12's white wing endplates) stay livery
            // slots; MaskBake gives them an opaque texture of that colour. Plain untextured slots are the paintable body.
            if (solid && coloured) continue;
            foreach (var b in inner.Blobs)
                if (b.GetType().GetProperty("Path") is { } p && p.GetValue(b) is string path && path.EndsWith(@"\carpaint_livery.materialbin", StringComparison.OrdinalIgnoreCase))
                    p.SetValue(b, @"Game:\Media\cars\_library\materials\exterior_misc\carpaint.materialbin");
            painted++;
        }
        if (painted > 0) log.Add($"    {painted} paint slot(s) without livery texture -> carpaint");
        return (mapping.Count + painted, unresolved);
    }
}
