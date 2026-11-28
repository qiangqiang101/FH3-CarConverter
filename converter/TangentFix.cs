// ForzaTech Studio's FM5/FH2 -> FH3 vertex conversion writes R10G10B10A2 tangents with negative components
// clamped to zero (FH3 stores (t + 1) / 2, as the studio's own viewer decodes them). On a mirrored car body
// one side's tangents therefore collapse and that side shades like chrome. This re-encodes every TANGENT
// element of the converted buffers from the source's half-float tangents, keeping the studio's A bits.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ForzaTools.Bundles;

static class TangentFix
{

    class Side
    {
        public Dictionary<int, byte[]> Buffers = new();
        public List<object> Layouts = new();
        public List<object> Meshes = new();
    }

    static Side Scan(Bundle bundle)
    {
        var side = new Side();
        foreach (var blob in bundle.Blobs)
        {
            var t = blob.GetType();
            if (t.Name == "VertexLayoutBlob") side.Layouts.Add(blob);
            else if (t.Name == "MeshBlob") side.Meshes.Add(blob);
            else if (t.Name == "VertexBufferBlob")
            {
                int id = -1; foreach (var m in blob.Metadatas) if (m.GetType().Name == "IdentifierMetadata") id = unchecked((int)Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
                var header = t.GetProperty("Header")!.GetValue(blob)!;
                side.Buffers[id] = (byte[])header.GetType().GetMethod("GetRawData")!.Invoke(header, null)!;
            }
        }
        return side;
    }

    static int Size(string f) => f switch
    {
        var s when s.Contains("R32G32B32A32") => 16, var s when s.Contains("R32G32B32_") => 12, var s when s.Contains("R32G32_") => 8,
        var s when s.Contains("R16G16B16A16") => 8, var s when s.Contains("R10G10B10A2") => 4, var s when s.Contains("R8G8B8A8") => 4,
        var s when s.Contains("R16G16_") => 4, var s when s.Contains("R32_") => 4, var s when s.Contains("R24_UNORM_X8") => 4, var s when s.Contains("X32_TYPELESS_G8X24") => 8,
        var s when s.Contains("R8G8_") => 2, var s when s.Contains("R16_") => 2, _ => 4,
    };

    // Slot-1 elements of a layout: (semantic name+index, format, byte offset).
    static List<(string name, string format, int offset)> Elements(object layout)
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

    static (int stride, int buffer, long offset) Slot1(object mesh)
    {
        foreach (var u in (IEnumerable)mesh.GetType().GetProperty("VertexBuffers")!.GetValue(mesh)!)
        {
            var ut = u.GetType();
            if (Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(u)) != 1) continue;
            return (Convert.ToInt32(ut.GetProperty("Stride")!.GetValue(u)), unchecked((int)Convert.ToInt64(ut.GetProperty("Index")!.GetValue(u))), Convert.ToInt64(ut.GetProperty("Offset")!.GetValue(u)));
        }
        return (0, -1, 0);
    }

    // Returns the number of tangent elements re-encoded (per mesh).
    public static int Apply(Bundle original, Bundle converted, List<string> log)
    {
        var src = Scan(original); var dst = Scan(converted);
        if (src.Meshes.Count != dst.Meshes.Count) { log.Add("    tangent fix skipped: mesh count differs"); return 0; }
        int fixedElements = 0, vertices = 0, normals = 0, colors = 0;
        var touched = new HashSet<(int buffer, long offset, int element)>();
        for (int mi = 0; mi < dst.Meshes.Count; mi++)
        {
            var sm = src.Meshes[mi]; var dm = dst.Meshes[mi];
            var (sStride, sBuf, sOff) = Slot1(sm); var (dStride, dBuf, dOff) = Slot1(dm);
            if (sStride == 0 || dStride == 0 || !src.Buffers.TryGetValue(sBuf, out var sData) || !dst.Buffers.TryGetValue(dBuf, out var dData)) continue;
            int count = Convert.ToInt32(dm.GetType().GetProperty("ReferencedVertexCount")!.GetValue(dm));
            var sElements = Elements(src.Layouts[(int)sm.GetType().GetProperty("VertexLayoutIndex")!.GetValue(sm)!]);
            var dElements = Elements(dst.Layouts[(int)dm.GetType().GetProperty("VertexLayoutIndex")!.GetValue(dm)!]);
            foreach (var (name, dFormat, dElementOffset) in dElements)
            {
                // Normals: FH3 keeps (y, z) in R16G16_SNORM and derives x; the studio wrote (x, y).
                if (name.StartsWith("NORMAL") && dFormat.Contains("R16G16_SNORM"))
                {
                    var sn = sElements.FirstOrDefault(e => e.name == name);
                    if (sn.format == null || !sn.format.Contains("R16G16B16A16_FLOAT") || !touched.Add((dBuf, 1, dElementOffset))) continue;
                    int nn = Math.Min(sData.Length / sStride, dData.Length / dStride);
                    for (int i = 0; i < nn; i++)
                    {
                        int sp = i * sStride + sn.offset;
                        float y = (float)BitConverter.ToHalf(sData, sp + 2), z = (float)BitConverter.ToHalf(sData, sp + 4);
                        if (float.IsNaN(y) || MathF.Abs(y) > 2) continue;
                        int dp = i * dStride + dElementOffset;
                        BitConverter.GetBytes((short)Math.Clamp((int)MathF.Round(y * 32767), -32767, 32767)).CopyTo(dData, dp);
                        BitConverter.GetBytes((short)Math.Clamp((int)MathF.Round(z * 32767), -32767, 32767)).CopyTo(dData, dp + 2);
                    }
                    normals++;
                    continue;
                }
                // Vertex colour: FH3 models carry COLOR0 (R8G8B8A8) with alpha 255 and a small red value; FM5/FH2
                // models have none and the studio writes zeros. Write FH3-like values (alpha 255, red 0.2).
                if (name.StartsWith("COLOR") && dFormat.Contains("R8G8B8A8"))
                {
                    if (!touched.Add((dBuf, 2, dElementOffset))) continue;
                    int nc = dData.Length / dStride;
                    for (int i = 0; i < nc; i++) { int dp = i * dStride + dElementOffset; dData[dp] = 51; dData[dp + 1] = 0; dData[dp + 2] = 0; dData[dp + 3] = 255; }
                    colors++;
                    continue;
                }
                if (!name.StartsWith("TANGENT") || !dFormat.Contains("R10G10B10A2")) continue;
                // Tangent frames are rebuilt per vertex below (both TANGENT elements at once).
            }
            // FH3 recovers the full normal from the tangent pair (normal = +-cross(T0, T1), the sign picked so
            // (y, z) matches NORMAL0). FM5 bodies leave TANGENT0 unused (-65504) and keep one tangent in
            // TANGENT1; the studio turns the sentinel into a zero vector and the frame collapses: the car then
            // shades like chrome on one side. Build a complete, orthonormal frame from the source normal and
            // whichever source tangent is valid: T0 = tangent, T1 = cross(N, T0), so cross(T0, T1) = N.
            {
                var sNormal = sElements.FirstOrDefault(e => e.name == "NORMAL0");
                var sT0 = sElements.FirstOrDefault(e => e.name == "TANGENT0");
                var sT1 = sElements.FirstOrDefault(e => e.name == "TANGENT1");
                var dT0 = dElements.FirstOrDefault(e => e.name == "TANGENT0");
                var dT1 = dElements.FirstOrDefault(e => e.name == "TANGENT1");
                bool ok = sNormal.format != null && sNormal.format.Contains("R16G16B16A16_FLOAT") && dT0.format != null && dT0.format.Contains("R10G10B10A2") && dT1.format != null && dT1.format.Contains("R10G10B10A2");
                if (ok && touched.Add((dBuf, 0, dT0.offset)))
                {
                    int n = Math.Min(sData.Length / sStride, dData.Length / dStride);
                    for (int i = 0; i < n; i++)
                    {
                        int sp = i * sStride;
                        var N = new System.Numerics.Vector3((float)BitConverter.ToHalf(sData, sp + sNormal.offset), (float)BitConverter.ToHalf(sData, sp + sNormal.offset + 2), (float)BitConverter.ToHalf(sData, sp + sNormal.offset + 4));
                        if (float.IsNaN(N.X) || MathF.Abs(N.X) > 2 || N.Length() < 0.5f) continue;
                        N = System.Numerics.Vector3.Normalize(N);
                        System.Numerics.Vector3? Read(int off) { if (off < 0) return null; var v = new System.Numerics.Vector3((float)BitConverter.ToHalf(sData, sp + off), (float)BitConverter.ToHalf(sData, sp + off + 2), (float)BitConverter.ToHalf(sData, sp + off + 4)); return float.IsNaN(v.X) || MathF.Abs(v.X) > 2 || v.Length() < 0.5f ? null : v; }
                        var t = (sT0.format != null && sT0.format.Contains("R16G16B16A16_FLOAT") ? Read(sT0.offset) : null) ?? (sT1.format != null && sT1.format.Contains("R16G16B16A16_FLOAT") ? Read(sT1.offset) : null);
                        System.Numerics.Vector3 T;
                        if (t.HasValue) { T = t.Value - N * System.Numerics.Vector3.Dot(t.Value, N); }   // re-orthogonalise
                        else T = System.Numerics.Vector3.Zero;
                        if (T.Length() < 0.1f) { T = System.Numerics.Vector3.Cross(N, System.Numerics.Vector3.UnitY); if (T.Length() < 0.1f) T = System.Numerics.Vector3.Cross(N, System.Numerics.Vector3.UnitZ); }
                        T = System.Numerics.Vector3.Normalize(T);
                        var B = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(N, T));
                        uint Pack(System.Numerics.Vector3 v, uint aBits) => (uint)Math.Clamp((int)MathF.Round((v.X + 1) * 0.5f * 1023), 0, 1023)
                            | (uint)Math.Clamp((int)MathF.Round((v.Y + 1) * 0.5f * 1023), 0, 1023) << 10
                            | (uint)Math.Clamp((int)MathF.Round((v.Z + 1) * 0.5f * 1023), 0, 1023) << 20 | aBits;
                        int dp0 = i * dStride + dT0.offset, dp1 = i * dStride + dT1.offset;
                        uint a0 = BitConverter.ToUInt32(dData, dp0) & 0xC0000000u, a1 = BitConverter.ToUInt32(dData, dp1) & 0xC0000000u;
                        BitConverter.GetBytes(Pack(T, a0)).CopyTo(dData, dp0);
                        BitConverter.GetBytes(Pack(B, a1)).CopyTo(dData, dp1);
                    }
                    vertices += n; fixedElements += 2;
                }
            }
        }
        // Write the modified raw data back into the buffer headers.
        foreach (var blob in converted.Blobs)
        {
            if (blob.GetType().Name != "VertexBufferBlob") continue;
            int id = -1; foreach (var m in blob.Metadatas) if (m.GetType().Name == "IdentifierMetadata") id = unchecked((int)Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
            if (!dst.Buffers.TryGetValue(id, out var data)) continue;
            var header = blob.GetType().GetProperty("Header")!.GetValue(blob)!;
            var set = header.GetType().GetMethod("SetRawData")!;
            set.Invoke(header, new object[] { data, data.Length, Convert.ToUInt16(header.GetType().GetProperty("Stride")!.GetValue(header)) });
        }
        if (fixedElements > 0 || normals > 0 || colors > 0) log.Add($"    tangent frames rebuilt: {fixedElements} element(s), {vertices} vertices; normals re-encoded as (y, z): {normals} element(s); vertex colours set: {colors} element(s)");
        return fixedElements;
    }
}
