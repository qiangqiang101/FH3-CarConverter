// FH3 models carry skeleton blobs at version 1.0; FM5/FH2 models (and FH3's own leftover F1 tyre) have 0.0.
// The byte layout is the same (count, then per bone: name, parent, first child, next, 4x4 matrix), so the
// version is simply raised.
using ForzaTools.Bundles;

static class SkeletonFix
{
    public static int Upgrade(Bundle bundle)
    {
        int n = 0;
        foreach (var blob in bundle.Blobs)
        {
            var t = blob.GetType();
            if (t.Name != "SkeletonBlob") continue;
            var p = t.GetProperty("VersionMajor")!;
            if (System.Convert.ToInt32(p.GetValue(blob)) != 0) continue;
            p.SetValue(blob, System.Convert.ChangeType(1, p.PropertyType));
            n++;
        }
        return n;
    }
}

static class SkeletonBones
{
    // Translation of a named bone in a modelbin's skeleton blob (e.g. boneSteeringWheelSpindle), or null.
    public static float[]? Position(byte[] modelbin, string boneName)
    {
        var bundle = new Bundle();
        bundle.Load(new System.IO.MemoryStream(modelbin));
        foreach (var blob in bundle.Blobs)
        {
            var t = blob.GetType();
            if (t.Name != "SkeletonBlob") continue;
            foreach (var bone in (System.Collections.IEnumerable)t.GetProperty("Bones")!.GetValue(blob)!)
            {
                var bt = bone.GetType();
                if ((string?)bt.GetProperty("Name")!.GetValue(bone) != boneName) continue;
                var m = (System.Numerics.Matrix4x4)bt.GetProperty("Matrix")!.GetValue(bone)!;
                return new[] { m.M41, m.M42, m.M43 };
            }
        }
        return null;
    }
}

static class SkeletonMatrices
{
    // The spindle orientation the game expects in the driver animations (the E21's: local X along the car, Y to the left, Z down).
    public static System.Numerics.Matrix4x4 Canonical(System.Numerics.Matrix4x4 m)
    {
        var r = m;
        r.M11 = 0; r.M12 = 0; r.M13 = 1;
        r.M21 = -1; r.M22 = 0; r.M23 = 0;
        r.M31 = 0; r.M32 = -1; r.M33 = 0;
        return r;
    }
    public static bool NeedsAxisFix(System.Numerics.Matrix4x4 m) => System.Math.Abs(m.M13) < 0.5f && System.Math.Abs(m.M33) > 0.7f;
    public static System.Numerics.Matrix4x4? Matrix(byte[] modelbin, string boneName)
    {
        var bundle = new Bundle();
        bundle.Load(new System.IO.MemoryStream(modelbin));
        foreach (var blob in bundle.Blobs)
        {
            var t = blob.GetType();
            if (t.Name != "SkeletonBlob") continue;
            foreach (var bone in (System.Collections.IEnumerable)t.GetProperty("Bones")!.GetValue(blob)!)
            {
                var bt = bone.GetType();
                if ((string?)bt.GetProperty("Name")!.GetValue(bone) != boneName) continue;
                return (System.Numerics.Matrix4x4)bt.GetProperty("Matrix")!.GetValue(bone)!;
            }
        }
        return null;
    }
}
