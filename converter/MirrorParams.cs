// FM5/FH2 mirror glass slots (specificuse\mirrorleft / mirrorright) use the live rear-view material, which stays
// black on converted models whatever data it is given. The glass takes FH3's chrome material instead (a static
// reflection of the surroundings).
using System;
using System.Collections.Generic;
using System.Linq;
using ForzaTools.Bundles;

static class MirrorParams
{
    static bool IsPath(object b, string suffix) =>
        b.GetType().GetProperty("Path")?.GetValue(b) is string p && p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    const string ChromePath = @"Game:\Media\cars\_library\materials\exterior_metal\chrome.materialbin";

    public static int Apply(Bundle bundle, string fh3Root, List<string> log)
    {
        int chrome = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            foreach (var b in inner.Blobs)
                if (IsPath(b, @"\mirrorleft.materialbin") || IsPath(b, @"\mirrorright.materialbin"))
                { b.GetType().GetProperty("Path")!.SetValue(b, ChromePath); chrome++; }
        }
        if (chrome > 0) log.Add($"    mirror glass: {chrome} slot(s) set to FH3's chrome material");
        return chrome;
    }
}
