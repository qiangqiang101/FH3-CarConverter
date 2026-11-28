// FH3 stores positions as R16G16B16A16_SNORM in a shared buffer (id -1): xyz = (p - PositionTranslate) /
// PositionScale, and W = the x component of the vertex normal (FH3 keeps only (y, z) of the normal in slot 1
// and takes x from here; verified on FH2 -> FH3 pairs of the same car). ForzaTech Studio leaves FM5/FH2
// positions as R32G32B32_FLOAT, so FH3 never sees the normal's x and one side of the car shades like
// chrome. This repacks the position buffer, sets one scale/translate on every mesh (FH3 does the same),
// rewrites the slot-0 usages (stride 8, offsets scaled) and the layouts' first element.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using ForzaTools.Bundles;

static class PositionPack
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const int SNORM16X4 = 13;   // DXGI_FORMAT_R16G16B16A16_SNORM
    const int PACKED_POS = 49;  // DXGI_FORMAT_R8G8_UNORM: what FH3 layouts carry in PackedFormats[0] for the position

    static int BufferId(BundleBlob blob)
    {
        foreach (var m in blob.Metadatas) if (m.GetType().Name == "IdentifierMetadata") return unchecked((int)Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
        return int.MinValue;
    }

    static (int stride, int buffer, long offset) Usage(object mesh, int slot)
    {
        foreach (var u in (IEnumerable)mesh.GetType().GetProperty("VertexBuffers")!.GetValue(mesh)!)
        {
            var ut = u.GetType();
            if (Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(u)) != slot) continue;
            return (Convert.ToInt32(ut.GetProperty("Stride")!.GetValue(u)), Convert.ToInt32(ut.GetProperty("Index")!.GetValue(u)), Convert.ToInt64(ut.GetProperty("Offset")!.GetValue(u)));
        }
        return (0, int.MinValue, 0);
    }

    // Byte offset of NORMAL0 within slot 1 of a layout, and its format.
    static (int offset, string format) NormalElement(object layout)
    {
        var lt = layout.GetType();
        var names = ((IEnumerable)lt.GetProperty("SemanticNames")!.GetValue(layout)!).Cast<object>().Select(o => o.ToString()!).ToList();
        int cursor = 0;
        foreach (var e in (IEnumerable)lt.GetProperty("Elements")!.GetValue(layout)!)
        {
            var et = e.GetType();
            object F(string n) => (et.GetProperty(n)?.GetValue(e) ?? et.GetField(n)!.GetValue(e))!;
            if (Convert.ToInt32(F("InputSlot")) != 1) continue;
            string format = F("Format").ToString()!;
            if (names[Convert.ToInt32(F("SemanticNameIndex"))] == "NORMAL" && Convert.ToInt32(F("SemanticIndex")) == 0) return (cursor, format);
            cursor += Size(format);
        }
        return (-1, "");
    }

    static int Size(string f) => f switch
    {
        var s when s.Contains("R32G32B32A32") => 16, var s when s.Contains("R32G32B32_") => 12, var s when s.Contains("R32G32_") => 8,
        var s when s.Contains("R16G16B16A16") => 8, var s when s.Contains("R10G10B10A2") => 4, var s when s.Contains("R8G8B8A8") => 4,
        var s when s.Contains("R16G16_") => 4, var s when s.Contains("R32_") => 4, var s when s.Contains("R24_UNORM_X8") => 4, var s when s.Contains("X32_TYPELESS_G8X24") => 8,
        var s when s.Contains("R8G8_") => 2, var s when s.Contains("R16_") => 2, _ => 4,
    };

    public static bool Apply(Bundle original, Bundle converted, List<string> log)
    {
        // Position buffer (id -1) of the converted model.
        BundleBlob? posBlob = null; object? header = null; byte[]? pos = null;
        var layouts = new List<object>(); var meshes = new List<object>();
        foreach (var blob in converted.Blobs)
        {
            var t = blob.GetType();
            if (t.Name == "VertexBufferBlob" && BufferId(blob) == -1) { posBlob = blob; header = t.GetProperty("Header")!.GetValue(blob)!; pos = (byte[])header.GetType().GetMethod("GetRawData")!.Invoke(header, null)!; }
            else if (t.Name == "VertexLayoutBlob") layouts.Add(blob);
            else if (t.Name == "MeshBlob") meshes.Add(blob);
        }
        if (posBlob == null || header == null || pos == null) { log.Add("    positions: no shared position buffer; left as is"); return false; }
        int stride = Convert.ToInt32(header.GetType().GetProperty("Stride")!.GetValue(header));
        if (stride != 12) { log.Add($"    positions: stride {stride}, not float3; left as is"); return false; }
        int count = pos.Length / 12;

        // Source meshes/buffers for the normals (same vertex order as the converted model).
        var srcMeshes = new List<object>(); var srcLayouts = new List<object>(); var srcBuffers = new Dictionary<int, byte[]>();
        foreach (var blob in original.Blobs)
        {
            var t = blob.GetType();
            if (t.Name == "MeshBlob") srcMeshes.Add(blob);
            else if (t.Name == "VertexLayoutBlob") srcLayouts.Add(blob);
            else if (t.Name == "VertexBufferBlob") { var h = t.GetProperty("Header")!.GetValue(blob)!; srcBuffers[BufferId(blob)] = (byte[])h.GetType().GetMethod("GetRawData")!.Invoke(h, null)!; }
        }
        if (srcMeshes.Count != meshes.Count) { log.Add("    positions: mesh count differs from the source; left as is"); return false; }

        var nx = new float[count]; var hasNx = new bool[count]; int filled = 0;
        for (int mi = 0; mi < meshes.Count; mi++)
        {
            var dm = meshes[mi]; var sm = srcMeshes[mi];
            var (s0, _, o0) = Usage(dm, 0);
            var (s1, b1, o1) = Usage(sm, 1);
            if (s0 != 12 || s1 == 0 || !srcBuffers.TryGetValue(b1, out var sData)) continue;
            int layoutIndex = (int)sm.GetType().GetProperty("VertexLayoutIndex")!.GetValue(sm)!;
            if (layoutIndex < 0 || layoutIndex >= srcLayouts.Count) continue;
            var (nOff, nFmt) = NormalElement(srcLayouts[layoutIndex]);
            if (nOff < 0 || !nFmt.Contains("R16G16B16A16_FLOAT")) continue;
            long basePos = o0 / 12; int n1 = (int)((sData.Length - o1) / s1);
            for (int k = 0; k < n1; k++)
            {
                long p = basePos + k; if (p < 0 || p >= count) break;
                int sp = (int)(o1 + (long)k * s1 + nOff);
                float x = (float)BitConverter.ToHalf(sData, sp), y = (float)BitConverter.ToHalf(sData, sp + 2), z = (float)BitConverter.ToHalf(sData, sp + 4);
                if (float.IsNaN(x) || MathF.Abs(x) > 2) continue;
                float len = MathF.Sqrt(x * x + y * y + z * z); if (len < 1e-6f) continue;
                if (!hasNx[p]) filled++;
                nx[p] = x / len; hasNx[p] = true;
            }
        }

        // Bounds -> one scale/translate for the whole model (FH3 does the same).
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        for (int i = 0; i < count; i++)
        {
            var p = new Vector3(BitConverter.ToSingle(pos, i * 12), BitConverter.ToSingle(pos, i * 12 + 4), BitConverter.ToSingle(pos, i * 12 + 8));
            min = Vector3.Min(min, p); max = Vector3.Max(max, p);
        }
        var translate = (min + max) * 0.5f; var scale = Vector3.Max((max - min) * 0.5f, new Vector3(1e-4f));

        var packed = new byte[count * 8];
        for (int i = 0; i < count; i++)
        {
            var p = new Vector3(BitConverter.ToSingle(pos, i * 12), BitConverter.ToSingle(pos, i * 12 + 4), BitConverter.ToSingle(pos, i * 12 + 8));
            var q = (p - translate) / scale;
            short S(float v) => (short)Math.Clamp((int)MathF.Round(Math.Clamp(v, -1f, 1f) * 32767f), -32767, 32767);
            BitConverter.GetBytes(S(q.X)).CopyTo(packed, i * 8);
            BitConverter.GetBytes(S(q.Y)).CopyTo(packed, i * 8 + 2);
            BitConverter.GetBytes(S(q.Z)).CopyTo(packed, i * 8 + 4);
            BitConverter.GetBytes(S(hasNx[i] ? nx[i] : 0f)).CopyTo(packed, i * 8 + 6);
        }

        // Buffer header.
        var ht = header.GetType();
        ht.GetMethod("SetRawData")!.Invoke(header, new object[] { packed, packed.Length, (ushort)8 });
        static object ConvertTo(object value, Type type) => type.IsEnum ? Enum.ToObject(type, Convert.ToInt64(value)) : Convert.ChangeType(value, type);
        void Set(object target, string name, object value)
        {
            var prop = target.GetType().GetProperty(name, Any);
            if (prop != null)
            {
                var setter = prop.GetSetMethod(true);
                if (setter != null) { setter.Invoke(target, new[] { ConvertTo(value, prop.PropertyType) }); return; }
            }
            var field = target.GetType().GetField(name, Any);
            if (field != null) field.SetValue(target, ConvertTo(value, field.FieldType));
        }
        Set(header, "Format", SNORM16X4);
        Set(header, "Stride", (ushort)8);
        Set(header, "Length", count);          // FH3: Length = vertex count, Size = bytes
        Set(header, "Size", packed.Length);
        string check = string.Join(" ", new[] { "Length", "Size", "Stride", "Format", "NumElements", "SubElementCount" }.Select(n => n + "=" + ht.GetProperty(n)?.GetValue(header)));

        // Mesh usages and scale/translate.
        foreach (var mesh in meshes)
        {
            var mt = mesh.GetType();
            foreach (var u in (IEnumerable)mt.GetProperty("VertexBuffers")!.GetValue(mesh)!)
            {
                var ut = u.GetType();
                if (Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(u)) != 0) continue;
                long off = Convert.ToInt64(ut.GetProperty("Offset")!.GetValue(u));
                ut.GetProperty("Offset")!.SetValue(u, Convert.ChangeType(off / 12 * 8, ut.GetProperty("Offset")!.PropertyType));
                ut.GetProperty("Stride")!.SetValue(u, Convert.ChangeType(8, ut.GetProperty("Stride")!.PropertyType));
            }
            mt.GetProperty("PositionScale")!.SetValue(mesh, new Vector4(scale, 0));
            mt.GetProperty("PositionTranslate")!.SetValue(mesh, new Vector4(translate, 0));
        }

        // Layouts: first element (slot 0) and its packed format.
        int layoutsChanged = 0;
        foreach (var layout in layouts)
        {
            var lt = layout.GetType();
            var elements = (IList)lt.GetProperty("Elements")!.GetValue(layout)!;
            for (int i = 0; i < elements.Count; i++)
            {
                var e = elements[i]!; var et = e.GetType();
                object F(string n) => (et.GetProperty(n)?.GetValue(e) ?? et.GetField(n)!.GetValue(e))!;
                if (Convert.ToInt32(F("InputSlot")) != 0) continue;
                Set(e, "Format", SNORM16X4);
                if (e.GetType().IsValueType) elements[i] = e;   // struct copy-back
                var packedList = (IList)lt.GetProperty("PackedFormats")!.GetValue(layout)!;
                if (i < packedList.Count) packedList[i] = Enum.ToObject(packedList[i]!.GetType(), PACKED_POS);
                layoutsChanged++;
            }
        }
        log.Add($"    positions packed to R16G16B16A16_SNORM: {count} vertices, normal x for {filled}, scale ({scale.X:0.###},{scale.Y:0.###},{scale.Z:0.###}) translate ({translate.X:0.###},{translate.Y:0.###},{translate.Z:0.###}), {layoutsChanged} layout element(s); header {check}");
        return true;
    }
}
