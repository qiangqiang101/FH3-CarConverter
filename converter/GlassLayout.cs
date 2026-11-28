// FH3's mirror shader reads a full vertex layout (position, normal, three texture-coordinate sets, a tangent and
// a vertex colour: 7 elements, 24 bytes per vertex in slot 1). FM5/FH2 mirror glass only has position, normal
// and one UV, and the studio cannot widen it because the mirror shader has no layout metadata, so FH3 draws the
// mirror black. This copies the layout of an FH3 car's mirror glass onto the model's mirror glass and rebuilds
// the vertex stream to match: normal and UV carried over, the other UV sets copied from the UV, a fixed
// tangent, and the vertex colour FH3 models carry.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using ForzaTools.Bundles;

static class GlassLayout
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    static int BufferId(BundleBlob blob)
    {
        foreach (var m in blob.Metadatas) if (m.GetType().Name == "IdentifierMetadata") return unchecked((int)Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
        return int.MinValue;
    }

    static string Field(object o, string n) => (o.GetType().GetProperty(n, Any)?.GetValue(o) ?? o.GetType().GetField(n, Any)?.GetValue(o))?.ToString() ?? "";

    // Material path of every MaterialBlob, in file order (MeshBlob.MaterialId indexes this list).
    static List<string> MaterialPaths(Bundle bundle)
    {
        var list = new List<string>();
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            string path = "";
            foreach (var b in inner.Blobs) if (b.GetType().GetProperty("Path")?.GetValue(b) is string p) path = p;
            list.Add(path);
        }
        return list;
    }

    static bool IsMirror(string path) =>
        path.EndsWith(@"\mirrorleft.materialbin", StringComparison.OrdinalIgnoreCase) || path.EndsWith(@"\mirrorright.materialbin", StringComparison.OrdinalIgnoreCase);

    static (int stride, int buffer, object usage)? Slot1(object mesh)
    {
        foreach (var u in (IEnumerable)mesh.GetType().GetProperty("VertexBuffers")!.GetValue(mesh)!)
        {
            var ut = u.GetType();
            if (Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(u)) == 1)
                return (Convert.ToInt32(ut.GetProperty("Stride")!.GetValue(u)), Convert.ToInt32(ut.GetProperty("Index")!.GetValue(u)), u);
        }
        return null;
    }

    static int Size(string f) =>
        f.Contains("R32G32B32A32") ? 16 : f.Contains("R32G32B32_") ? 12 : f.Contains("R32G32_") ? 8 : f.Contains("R16G16B16A16") ? 8 :
        f.Contains("R10G10B10A2") || f.Contains("R8G8B8A8") || f.Contains("R16G16_") ? 4 : 4;

    // The glass layout (as a layout blob) of an FH3 car's mirror model, or null.
    static Bundle? templateBundle;
    static object? Template(string fh3Root, List<string> log)
    {
        string zip = Path.Combine(fh3Root, "media", "cars", "ALF_4C_14.zip");
        if (!File.Exists(zip)) { log.Add("    mirror glass: FH3 reference car not found; left as is"); return null; }
        using var archive = ZipFile.OpenRead(zip);
        var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("Doors/wingMirrorL_a.modelbin", StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;
        using var s = entry.Open(); using var m = new MemoryStream(); s.CopyTo(m);
        var bundle = new Bundle(); bundle.Load(new MemoryStream(m.ToArray()));
        templateBundle = bundle;
        var paths = MaterialPaths(bundle);
        var layouts = bundle.Blobs.Where(b => b.GetType().Name == "VertexLayoutBlob").ToList();
        foreach (var mesh in bundle.Blobs.Where(b => b.GetType().Name == "MeshBlob"))
        {
            int mat = Convert.ToInt32(mesh.GetType().GetProperty("MaterialId")!.GetValue(mesh));
            if (mat < 0 || mat >= paths.Count || !IsMirror(paths[mat])) continue;
            int li = Convert.ToInt32(mesh.GetType().GetProperty("VertexLayoutIndex")!.GetValue(mesh));
            if (li >= 0 && li < layouts.Count) return layouts[li];
        }
        return null;
    }

    public static int Apply(Bundle bundle, string fh3Root, List<string> log)
    {
        var paths = MaterialPaths(bundle);
        var meshes = bundle.Blobs.Where(b => b.GetType().Name == "MeshBlob").ToList();
        var layouts = bundle.Blobs.Where(b => b.GetType().Name == "VertexLayoutBlob").ToList();
        var buffers = new Dictionary<int, BundleBlob>();
        foreach (var b in bundle.Blobs) if (b.GetType().Name == "VertexBufferBlob") buffers[BufferId(b)] = b;

        // Glass meshes -> (layout, slot-1 buffer) pairs to widen.
        var pairs = new HashSet<(int layout, int buffer)>();
        foreach (var mesh in meshes)
        {
            int mat = Convert.ToInt32(mesh.GetType().GetProperty("MaterialId")!.GetValue(mesh));
            if (mat < 0 || mat >= paths.Count || !IsMirror(paths[mat])) continue;
            var s1 = Slot1(mesh); if (s1 == null) continue;
            pairs.Add((Convert.ToInt32(mesh.GetType().GetProperty("VertexLayoutIndex")!.GetValue(mesh)), s1.Value.buffer));
        }
        if (pairs.Count == 0) return 0;
        var template = Template(fh3Root, log);
        if (template == null) { log.Add("    mirror glass: no FH3 glass layout to copy; left as is"); return 0; }
        var tt = template.GetType();
        var tElements = ((IEnumerable)tt.GetProperty("Elements")!.GetValue(template)!).Cast<object>().ToList();
        var tPacked = ((IEnumerable)tt.GetProperty("PackedFormats")!.GetValue(template)!).Cast<object>().ToList();
        var tSlot1 = tElements.Where(e => Field(e, "InputSlot") == "1").Select(e => Field(e, "Format")).ToList();
        int newStride = tSlot1.Sum(Size);

        int converted = 0;
        foreach (var (layoutIndex, bufferIndex) in pairs)
        {
            if (layoutIndex < 0 || layoutIndex >= layouts.Count || !buffers.TryGetValue(bufferIndex, out var bufBlob)) continue;
            var layout = layouts[layoutIndex]; var lt = layout.GetType();
            var elements = ((IEnumerable)lt.GetProperty("Elements")!.GetValue(layout)!).Cast<object>().ToList();
            var slot1 = elements.Where(e => Field(e, "InputSlot") == "1").ToList();
            // Where each wanted element sits in the current slot-1 vertex.
            int normalAt = -1, uvAt = -1, tangentAt = -1, colourAt = -1, oldStride = 0;
            foreach (var e in slot1)
            {
                string f = Field(e, "Format");
                if (f.Contains("R16G16_SNORM") && normalAt < 0) normalAt = oldStride;
                else if (f.Contains("R16G16_UNORM") && uvAt < 0) uvAt = oldStride;
                else if (f.Contains("R10G10B10A2") && tangentAt < 0) tangentAt = oldStride;
                else if (f.Contains("R8G8B8A8") && colourAt < 0) colourAt = oldStride;
                oldStride += Size(f);
            }
            if (normalAt < 0) { log.Add($"    mirror glass: layout {layoutIndex} has no packed normal; left as is"); continue; }
            // Other meshes sharing this layout or buffer must be widened too; check they are glass or fall back.
            var users = meshes.Where(m => Convert.ToInt32(m.GetType().GetProperty("VertexLayoutIndex")!.GetValue(m)) == layoutIndex).ToList();
            var bufferUsers = meshes.Where(m => Slot1(m) is { } q && q.buffer == bufferIndex).ToList();
            if (users.Except(bufferUsers).Any() || bufferUsers.Except(users).Any()) { log.Add($"    mirror glass: layout {layoutIndex} is shared with other buffers; left as is"); continue; }

            var header = bufBlob.GetType().GetProperty("Header")!.GetValue(bufBlob)!; var ht = header.GetType();
            var oldData = (byte[])ht.GetMethod("GetRawData")!.Invoke(header, null)!;
            var uses = users.Select(m => Slot1(m)!.Value).ToList();
            if (uses.Any(u => u.stride != oldStride)) { log.Add($"    mirror glass: usage stride {uses[0].stride} differs from the layout's {oldStride}; left as is"); continue; }
            int vertices = oldData.Length / oldStride;
            var data = new byte[vertices * newStride];
            for (int v = 0; v < vertices; v++)
            {
                int o = v * newStride, i = v * oldStride, at = 0;
                foreach (var f in tSlot1)
                {
                    if (f.Contains("R16G16_SNORM")) Buffer.BlockCopy(oldData, i + normalAt, data, o + at, 4);                       // normal (y, z)
                    else if (f.Contains("R16G16_UNORM")) { if (uvAt >= 0) Buffer.BlockCopy(oldData, i + uvAt, data, o + at, 4); }  // UV sets copy the UV
                    else if (f.Contains("R10G10B10A2"))
                    {
                        if (tangentAt >= 0) Buffer.BlockCopy(oldData, i + tangentAt, data, o + at, 4);
                        else BitConverter.GetBytes(512u | (512u << 10) | (1023u << 20) | (3u << 30)).CopyTo(data, o + at);           // tangent (0, 0, 1)
                    }
                    else if (f.Contains("R8G8B8A8"))
                    {
                        if (colourAt >= 0) Buffer.BlockCopy(oldData, i + colourAt, data, o + at, 4);
                        else { data[o + at] = 51; data[o + at + 1] = 0; data[o + at + 2] = 0; data[o + at + 3] = 255; }               // vertex colour
                    }
                    at += Size(f);
                }
            }

            // Buffer header and mesh usages.
            ht.GetMethod("SetRawData")!.Invoke(header, new object[] { data, data.Length, (ushort)newStride });
            void Set(object target, string name, object value)
            {
                var prop = target.GetType().GetProperty(name, Any);
                if (prop?.GetSetMethod(true) is { } setter) { setter.Invoke(target, new[] { Convert.ChangeType(value, prop.PropertyType) }); return; }
                var field = target.GetType().GetField(name, Any);
                if (field != null) field.SetValue(target, Convert.ChangeType(value, field.FieldType));
            }
            Set(header, "Stride", (ushort)newStride); Set(header, "Length", vertices); Set(header, "Size", data.Length);
            foreach (var m in users)
            {
                var (stride, buffer, usage) = Slot1(m)!.Value; var ut = usage.GetType();
                long off = Convert.ToInt64(ut.GetProperty("Offset")!.GetValue(usage));
                ut.GetProperty("Offset")!.SetValue(usage, Convert.ChangeType(off / oldStride * newStride, ut.GetProperty("Offset")!.PropertyType));
                ut.GetProperty("Stride")!.SetValue(usage, Convert.ChangeType(newStride, ut.GetProperty("Stride")!.PropertyType));
            }

            // Layout: the position element stays (it was already packed), the rest comes from the FH3 glass layout.
            var list = (IList)lt.GetProperty("Elements")!.GetValue(layout)!;
            var packedList = (IList)lt.GetProperty("PackedFormats")!.GetValue(layout)!;
            var first = list[0];
            list.Clear(); packedList.Clear();
            for (int k = 0; k < tElements.Count; k++)
            {
                list.Add(k == 0 ? first : tElements[k]);
                packedList.Add(tPacked[k]);
            }
            var names = lt.GetProperty("SemanticNames")!.GetValue(layout) as IList;
            var tNames = tt.GetProperty("SemanticNames")!.GetValue(template) as IList;
            if (names != null && tNames != null) { names.Clear(); foreach (var n in tNames) names.Add(n); }
            var flags = lt.GetProperty("Flags")!; if (flags.CanWrite) flags.SetValue(layout, tt.GetProperty("Flags")!.GetValue(template));
            converted++;
            log.Add($"    mirror glass: layout {layoutIndex} widened to FH3's {tElements.Count} elements, {vertices} vertices, stride {oldStride} -> {newStride}");
        }
        return converted;
    }

}
