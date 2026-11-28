// FH3's livery paint shader needs to be told that a slot is an alpha-masked decal: FH2's own decal panels
// (for example the Chevelle stripes, shipped unchanged in FH3) carry Bool 0xe159d67b = True, Bool 0x7169ac81 =
// False, Float 0x18f91688 = 1 and Bool 0xff73057f = True next to the colour and opacity textures. FM5 panels
// ship only the colour texture; without the switch the whole panel is drawn opaque (white under gloss =
// "chrome"). Textured slots get the Chevelle set; slots without a texture get FH3's plain-paint defaults.
using System;
using System.Collections;
using System.Collections.Generic;
using ForzaTools.Bundles;

static class LiveryParams
{
    public static int Apply(Bundle bundle, List<string> log)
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
            if (!livery || parameters == null || parameters.Count == 0) continue;
            var sample = parameters[0]!; var pt = sample.GetType();
            var hashes = new HashSet<uint>();
            foreach (var p in parameters) hashes.Add(Convert.ToUInt32(pt.GetProperty("NameHash")!.GetValue(p)));
            var typeEnum = pt.GetProperty("Type")!.PropertyType;
            object Make(uint hash, string type, Guid guid, object value)
            {
                var p = Activator.CreateInstance(pt)!;
                pt.GetProperty("VersionMajor")!.SetValue(p, (byte)3);
                pt.GetProperty("VersionMinor")!.SetValue(p, (byte)0);
                pt.GetProperty("NameHash")!.SetValue(p, hash);
                pt.GetProperty("Type")!.SetValue(p, Enum.Parse(typeEnum, type));
                pt.GetProperty("Guid")!.SetValue(p, guid);
                pt.GetProperty("Value")!.SetValue(p, value);
                return p;
            }
            bool textured = hashes.Contains(0x10350bbc);
            if (textured)
            {
                // Full-colour decal, as FH3's own full-colour badges declare it (AMC Pacer, Camaro Z28): the
                // texture's own colours and alpha are used. (0xe159d67b = True would make it a single-colour
                // mask tinted with the slot colour: every logo turns white.)
                bool hadFm5Mask = false;
                foreach (var q0 in parameters)
                    if (Convert.ToUInt32(pt.GetProperty("NameHash")!.GetValue(q0)) == 0x66e53f62)
                    {
                        var v0 = pt.GetProperty("Value")!.GetValue(q0);
                        string t0 = v0 as string ?? v0?.GetType().GetProperty("Path")?.GetValue(v0)?.ToString() ?? "";
                        hadFm5Mask = t0.Contains("_opac", StringComparison.OrdinalIgnoreCase);
                    }
                var fm5Tint = new System.Numerics.Vector4(1f, 1f, 1f, 1f);
                foreach (var q1 in parameters)
                    if (Convert.ToUInt32(pt.GetProperty("NameHash")!.GetValue(q1)) == 0x14a502 && pt.GetProperty("Value")!.GetValue(q1) is System.Numerics.Vector4 tv1)
                        fm5Tint = new System.Numerics.Vector4(tv1.X, tv1.Y, tv1.Z, 1f);
                var keep = new HashSet<uint> { 0x10350bbc, 0x66e53f62 };
                for (int i = parameters.Count - 1; i >= 0; i--)
                    if (!keep.Contains(Convert.ToUInt32(pt.GetProperty("NameHash")!.GetValue(parameters[i])))) parameters.RemoveAt(i);
                bool sw7169 = true, swff73 = true;
                if (hadFm5Mask) sw7169 = swff73 = false;   // FH3 mask layout; flat fills keep the full-colour switches
                parameters.Insert(0, Make(0x7169ac81, "Bool", new Guid("a5f4fa5b-f3b6-4323-ac5b-41f9b9cf1516"), sw7169));
                parameters.Insert(1, Make(0xe159d67b, "Bool", new Guid("46289350-8b60-4ec7-b4b5-8939995b69e3"), hadFm5Mask));
                float glossValue = 1f;
                parameters.Insert(2, Make(0x18f91688, "Float", new Guid("0aab216f-79ec-4239-b5c2-f3db6a489659"), glossValue));
                parameters.Insert(3, Make(0xff73057f, "Bool", new Guid("c69f698b-9966-465f-b156-49113cb6f392"), swff73));
                parameters.Insert(4, Make(0x14a502, "Color", new Guid("e4d578fb-1cd2-4abe-bc6d-5ff5c4518031"), new System.Numerics.Vector4(0.007f, 0.007f, 0.007f, 1f)));
                parameters.Insert(5, Make(0x78004a9c, "Bool", new Guid("47a0845e-08d5-4493-9661-154aa76ac14d"), false));
                parameters.Insert(6, Make(0xd047a271, "Bool", new Guid("ce0d538d-51fc-4110-931f-d69767e81f15"), false));
                if (hadFm5Mask)
                {
                    // In the mask layout the decal colour is the paint colour parameter of FH3's library livery materials.
                    parameters.Add(Make(0xc0cb2820, "Color", new Guid("10ebcfc5-5acf-4ea9-9b14-0d50ceb610f8"), fm5Tint));
                    added++;
                }
                added += 7;
                continue;
            }
            if (!hashes.Contains(0xe159d67b)) { parameters.Insert(0, Make(0xe159d67b, "Bool", new Guid("46289350-8b60-4ec7-b4b5-8939995b69e3"), false)); added++; }
            if (!hashes.Contains(0x14a502)) { parameters.Insert(1, Make(0x14a502, "Color", new Guid("e4d578fb-1cd2-4abe-bc6d-5ff5c4518031"), new System.Numerics.Vector4(0.007f, 0.007f, 0.007f, 1f))); added++; }
            if (!hashes.Contains(0x78004a9c)) { parameters.Insert(2, Make(0x78004a9c, "Bool", new Guid("47a0845e-08d5-4493-9661-154aa76ac14d"), false)); added++; }
        }
        if (added > 0) log.Add($"    {added} livery paint parameter(s) set (decal switches / FH3 defaults)");
        return added;
    }
}
