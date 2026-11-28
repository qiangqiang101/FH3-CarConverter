// EXPERIMENTAL, NOT FINISHED (opt-in: FTCAR_WHEELAXIS=rot).
// Some FM5 cars (Renault Formula E, Infiniti Indy Lights) have the steering spindle bone with local Z along the column
// and X lateral, where FH3 turns the wheel about the bone's local X: their wheel pitches face up / face down when you
// steer. The fix has two halves:
//  1. Program.cs writes SkeletonMatrices.Canonical(spindle) (the E21's orientation) as the wheel orientation of the
//     driver animations, so the animation turns the wheel about the column.
//  2. This file pre-multiplies the vertices (and the half4 normals/tangents of the source model, before TangentFix and
//     PositionPack read them) of the meshes bound to the spindle bone by W = A * C^-1 * A * C^-1 (A = the bone's own
//     rotation, C = Canonical) so the wheel keeps the pose it was authored in. Meshes centred on the bone origin are
//     bone-local and rotate about the origin; wheel-sized meshes centred near the spindle are car-space and rotate about
//     the spindle position; the big column / dash structure meshes are left alone.
// Status: on the Renault and the Indy Lights the wheel then stands upright and turns about the column, but the grips
// and the centre piece came out separated / in odd places (user report), so a part of the model is still not treated
// right. Re-saving (Serialize) the FM5 source bundle hangs the converter, which is why everything is done in memory.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ForzaTools.Bundles;

static class WheelAxisRotate
{
    static int BufferId(BundleBlob blob)
    {
        foreach (var m in blob.Metadatas) if (m.GetType().Name == "IdentifierMetadata") return unchecked((int)Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
        return int.MinValue;
    }

    static int Size(string f) => f switch
    {
        var s when s.Contains("R32G32B32A32") => 16, var s when s.Contains("R32G32B32_") => 12, var s when s.Contains("R32G32_") => 8,
        var s when s.Contains("R16G16B16A16") => 8, var s when s.Contains("R10G10B10A2") => 4, var s when s.Contains("R8G8B8A8") => 4,
        var s when s.Contains("R16G16_") => 4, var s when s.Contains("R32_") => 4, var s when s.Contains("R24_UNORM_X8") => 4, var s when s.Contains("X32_TYPELESS_G8X24") => 8,
        var s when s.Contains("R8G8_") => 2, var s when s.Contains("R16_") => 2, _ => 4,
    };

    static (int stride, int buffer, long offset) Usage(object mesh, int slot)
    {
        foreach (var u in (IEnumerable)mesh.GetType().GetProperty("VertexBuffers")!.GetValue(mesh)!)
        {
            var ut = u.GetType();
            if (Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(u)) != slot) continue;
            return (Convert.ToInt32(ut.GetProperty("Stride")!.GetValue(u)), unchecked((int)Convert.ToInt64(ut.GetProperty("Index")!.GetValue(u))), Convert.ToInt64(ut.GetProperty("Offset")!.GetValue(u)));
        }
        return (0, int.MinValue, 0);
    }

    static List<(string name, string format, int offset)> Slot1Elements(object layout)
    {
        var lt = layout.GetType();
        var names = ((IEnumerable)lt.GetProperty("SemanticNames")!.GetValue(layout)!).Cast<object>().Select(o => o.ToString()!).ToList();
        var list = new List<(string, string, int)>();
        int cursor = 0;
        foreach (var e in (IEnumerable)lt.GetProperty("Elements")!.GetValue(layout)!)
        {
            var et = e.GetType();
            object F(string n) => (et.GetProperty(n)?.GetValue(e) ?? et.GetField(n)!.GetValue(e))!;
            if (Convert.ToInt32(F("InputSlot")) != 1) continue;
            string format = F("Format").ToString()!;
            list.Add((names[Convert.ToInt32(F("SemanticNameIndex"))] + Convert.ToInt32(F("SemanticIndex")), format, cursor));
            cursor += Size(format);
        }
        return list;
    }

    static int VertexCount(object mesh)
    {
        var mt = mesh.GetType();
        int count = Convert.ToInt32(mt.GetProperty("ReferencedVertexCount")!.GetValue(mesh));
        int maxRef = count - 1;
        if (mt.GetProperty("ReferencedVertexIndices")?.GetValue(mesh) is IEnumerable refs) foreach (var r in refs) maxRef = Math.Max(maxRef, Convert.ToInt32(r));
        return maxRef + 1;
    }

    public static int Apply(Bundle original, Bundle converted, List<string> log)
    {
        if (Environment.GetEnvironmentVariable("FTCAR_WHEELAXIS") != "rot") return 0;
        int bone = -1; Matrix4x4 m = default;
        foreach (var blob in original.Blobs)
        {
            if (blob.GetType().Name != "SkeletonBlob") continue;
            int i = 0;
            foreach (var b in (IEnumerable)blob.GetType().GetProperty("Bones")!.GetValue(blob)!)
            {
                var bt = b.GetType();
                if ((string?)bt.GetProperty("Name")!.GetValue(b) == "boneSteeringWheelSpindle") { bone = i; m = (Matrix4x4)bt.GetProperty("Matrix")!.GetValue(b)!; }
                i++;
            }
        }
        if (bone < 0 || !SkeletonMatrices.NeedsAxisFix(m)) return 0;

        // Vertices are bone-local. Game: world = v * A_anim * K with K = A_bind^-1 * Canon; the animation carries Canon (X along the
        // car, so the wheel turns about the column), and v is pre-multiplied by W so the result is the authored pose v * A_bind:
        // W = A_bind * Canon^-1 * A_bind * Canon^-1.
        var a = m; a.M14 = a.M24 = a.M34 = 0; a.M41 = a.M42 = a.M43 = 0; a.M44 = 1;
        var cn = SkeletonMatrices.Canonical(Matrix4x4.Identity); cn.M44 = 1;
        var cnInv = Matrix4x4.Transpose(cn);
        var d = Matrix4x4.Multiply(Matrix4x4.Multiply(Matrix4x4.Multiply(a, cnInv), a), cnInv);
        // Meshes bound to the spindle bone are either bone-local (centred on the bone origin: Renault wheel) or in car space
        // (centred near the spindle position: Renault column, Indy Lights wheel). Car-space ones turn about the spindle:
        // v'' = P + (v - P) * A^-1 * W * A.
        var pivot = new Vector3(m.M41, m.M42, m.M43);
        var dMs = Matrix4x4.Multiply(Matrix4x4.Multiply(Matrix4x4.Transpose(a), d), a);

        // Converted model: float3 positions in the shared buffer (id -1).
        object? posHeader = null; byte[]? pos = null;
        var dstMeshes = new List<object>();
        foreach (var blob in converted.Blobs)
        {
            var t = blob.GetType();
            if (t.Name == "VertexBufferBlob" && BufferId(blob) == -1) { posHeader = t.GetProperty("Header")!.GetValue(blob)!; pos = (byte[])posHeader.GetType().GetMethod("GetRawData")!.Invoke(posHeader, null)!; }
            else if (t.Name == "MeshBlob") dstMeshes.Add(blob);
        }
        // Source model: half4 normals/tangents.
        var srcMeshes = new List<object>(); var srcLayouts = new List<object>();
        var srcBuffers = new Dictionary<int, (object header, byte[] raw)>();
        foreach (var blob in original.Blobs)
        {
            var t = blob.GetType();
            if (t.Name == "MeshBlob") srcMeshes.Add(blob);
            else if (t.Name == "VertexLayoutBlob") srcLayouts.Add(blob);
            else if (t.Name == "VertexBufferBlob") { var h = t.GetProperty("Header")!.GetValue(blob)!; srcBuffers[BufferId(blob)] = (h, (byte[])h.GetType().GetMethod("GetRawData")!.Invoke(h, null)!); }
        }
        if (posHeader == null || pos == null || srcMeshes.Count != dstMeshes.Count) { log.Add("    steering wheel mesh: layout not as expected; left as is"); return 0; }
        var hp = posHeader.GetType();
        if (Convert.ToInt32(hp.GetProperty("Stride")!.GetValue(posHeader)) != 12) { log.Add("    steering wheel mesh: positions are not float3; left as is"); return 0; }

        var donePos = new HashSet<long>(); var doneAux = new HashSet<(int, int, long)>();
        var touchedAux = new HashSet<int>();
        int rotated = 0;
        for (int mi = 0; mi < dstMeshes.Count; mi++)
        {
            var dm = dstMeshes[mi]; var sm = srcMeshes[mi];
            if (Convert.ToInt32(dm.GetType().GetProperty("RigidBoneIndex")!.GetValue(dm)) != bone) continue;
            int n = VertexCount(dm);
            var (s0, _, o0) = Usage(dm, 0);
            bool carSpace = false, wheelSized = false;
            if (s0 == 12)
            {
                long bp = o0 / 12; var bmin = new Vector3(float.MaxValue); var bmax = new Vector3(float.MinValue);
                for (int k = 0; k < n; k++)
                {
                    long p = bp + k; if (p < 0 || (p + 1) * 12 > pos.Length) continue;
                    var v = new Vector3(BitConverter.ToSingle(pos, (int)p * 12), BitConverter.ToSingle(pos, (int)p * 12 + 4), BitConverter.ToSingle(pos, (int)p * 12 + 8));
                    bmin = Vector3.Min(bmin, v); bmax = Vector3.Max(bmax, v);
                }
                var centre = (bmin + bmax) * 0.5f;
                carSpace = centre.Length() > 0.25f;   // bone-local meshes are centred on the bone origin
                var ext = bmax - bmin;
                wheelSized = Vector3.Distance(centre, pivot) < 0.3f && ext.X < 0.3f && ext.Y < 0.3f && ext.Z < 0.3f;
            }
            if (carSpace && !wheelSized) continue;   // large car-space parts (column, dash structure) stay put
            var dUse = carSpace ? dMs : d;
            if (s0 == 12)
            {
                long basePos = o0 / 12;
                for (int k = 0; k < n; k++)
                {
                    long p = basePos + k;
                    if (p < 0 || (p + 1) * 12 > pos.Length || !donePos.Add(p)) continue;
                    int at = (int)p * 12;
                    var v = new Vector3(BitConverter.ToSingle(pos, at), BitConverter.ToSingle(pos, at + 4), BitConverter.ToSingle(pos, at + 8));
                    v = carSpace ? Vector3.TransformNormal(v - pivot, dUse) + pivot : Vector3.TransformNormal(v, dUse);
                    BitConverter.GetBytes(v.X).CopyTo(pos, at); BitConverter.GetBytes(v.Y).CopyTo(pos, at + 4); BitConverter.GetBytes(v.Z).CopyTo(pos, at + 8);
                    rotated++;
                }
            }
            var (s1, b1, o1) = Usage(sm, 1);
            if (s1 == 0 || !srcBuffers.TryGetValue(b1, out var aux)) continue;
            int li = Convert.ToInt32(sm.GetType().GetProperty("VertexLayoutIndex")!.GetValue(sm));
            if (li < 0 || li >= srcLayouts.Count) continue;
            long baseAux = o1 / s1;
            foreach (var (name, format, off) in Slot1Elements(srcLayouts[li]))
            {
                if (!(name.StartsWith("NORMAL") || name.StartsWith("TANGENT") || name.StartsWith("BINORMAL")) || !format.Contains("R16G16B16A16_FLOAT")) continue;
                for (int k = 0; k < n; k++)
                {
                    long idx = baseAux + k;
                    int at = (int)idx * s1 + off;
                    if (idx < 0 || at + 8 > aux.raw.Length || !doneAux.Add((b1, off, idx))) continue;
                    var v = new Vector3((float)BitConverter.ToHalf(aux.raw, at), (float)BitConverter.ToHalf(aux.raw, at + 2), (float)BitConverter.ToHalf(aux.raw, at + 4));
                    if (float.IsNaN(v.X) || MathF.Abs(v.X) > 2 || v.LengthSquared() < 0.25f) continue;
                    v = Vector3.TransformNormal(v, dUse);
                    BitConverter.GetBytes((Half)v.X).CopyTo(aux.raw, at); BitConverter.GetBytes((Half)v.Y).CopyTo(aux.raw, at + 2); BitConverter.GetBytes((Half)v.Z).CopyTo(aux.raw, at + 4);
                    touchedAux.Add(b1);
                }
            }
        }
        if (rotated == 0) return 0;
        hp.GetMethod("SetRawData")!.Invoke(posHeader, new object[] { pos, pos.Length, Convert.ToUInt16(hp.GetProperty("Stride")!.GetValue(posHeader)) });
        foreach (var id in touchedAux)
        {
            var (h, raw) = srcBuffers[id]; var ht = h.GetType();
            ht.GetMethod("SetRawData")!.Invoke(h, new object[] { raw, raw.Length, Convert.ToUInt16(ht.GetProperty("Stride")!.GetValue(h)) });
        }
        log.Add($"    steering wheel mesh: {rotated} vertices turned about the spindle to match the swapped axes");
        return rotated;
    }
}
