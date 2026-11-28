// World orientation of a bone of the FH3 driver rig in a car's idle pose, walking the skeleton of
// media\drivers\male.zip\driver.gr2 with the constant-pose tracks of the animation.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;

static class BodyMeasure
{
    // World orientation of a bone in the pose of `animGr2` on the FH3 male rig (media\drivers\male.zip).
    public static Quaternion? WorldOrientation(string rigGr2, string animGr2, string bone)
    {
        var skel = ParseSkeleton(Capture(rigGr2));
        var anim = ParseAnim(Capture(animGr2));
        var world = new Dictionary<string, (Vector3 p, Quaternion q)>();
        foreach (var b in skel)
        {
            Vector3 lp = b.pos; Quaternion lq = b.rot;
            if (anim.TryGetValue(b.name, out var a)) { if (a.pos != null) lp = a.pos.Value; if (a.rot != null) lq = a.rot.Value; }
            if (b.parent < 0 || !world.TryGetValue(skel[b.parent].name, out var pw)) world[b.name] = (lp, lq);
            else world[b.name] = (pw.p + Vector3.Transform(lp, pw.q), Quaternion.Normalize(pw.q * lq));
        }
        return world.TryGetValue(bone, out var w) ? w.q : null;
    }

    static string Capture(string gr2)
    {
        var old = Console.Out;
        var sw = new StringWriter();
        Console.SetOut(sw);
        try { GrannyDump.Run(new[] { gr2 }); } finally { Console.SetOut(old); }
        return sw.ToString();
    }

    record Bone(string name, int parent, Vector3 pos, Quaternion rot);

    static List<Bone> ParseSkeleton(string text)
    {
        var list = new List<Bone>();
        var m = Regex.Matches(text, @"Name = ""([^""]+)""\s+ParentIndex = (-?\d+)\s+Transform = transform flags \d+ pos \(([^)]*)\) orient \(([^)]*)\)");
        foreach (Match x in m)
        {
            var p = F(x.Groups[3].Value); var o = F(x.Groups[4].Value);
            list.Add(new Bone(x.Groups[1].Value, int.Parse(x.Groups[2].Value), new Vector3(p[0], p[1], p[2]), new Quaternion(o[0], o[1], o[2], o[3])));
        }
        return list;
    }

    static Dictionary<string, (Vector3? pos, Quaternion? rot)> ParseAnim(string text)
    {
        var d = new Dictionary<string, (Vector3?, Quaternion?)>();
        var tracks = Regex.Split(text, @"\n          Name = ");
        foreach (var t in tracks)
        {
            var nm = Regex.Match(t, @"^""([^""]+)""");
            if (!nm.Success) continue;
            Vector3? pos = null; Quaternion? rot = null;
            var om = Regex.Match(t, @"OrientationCurve[\s\S]*?CurveDataHeader_D4Constant32f[\s\S]*?Controls = ([-\d.eE ]+)");
            var pm = Regex.Match(t, @"PositionCurve[\s\S]*?CurveDataHeader_D3Constant32f[\s\S]*?Controls = ([-\d.eE ]+)");
            int oi = t.IndexOf("OrientationCurve"), pi = t.IndexOf("PositionCurve"), si = t.IndexOf("ScaleShearCurve");
            if (om.Success && om.Index < pi) { var v = F(om.Groups[1].Value); rot = new Quaternion(v[0], v[1], v[2], v[3]); }
            if (pm.Success && pm.Index < si) { var v = F(pm.Groups[1].Value); pos = new Vector3(v[0], v[1], v[2]); }
            d[nm.Groups[1].Value] = (pos, rot);
        }
        return d;
    }

    static float[] F(string s) { var parts = s.Trim().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries); var r = new float[parts.Length]; for (int i = 0; i < parts.Length; i++) r[i] = float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture); return r; }
}

