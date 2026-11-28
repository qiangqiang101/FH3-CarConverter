// ForzaTech Studio converts only a model's main vertex layout (and the vertex buffers of its meshes); the
// other layouts get "version updated only", so their meshes are misread by FH3 (black). This runs the
// studio's own layout+vertex-buffer conversion for every other layout too, through reflection on its
// private helpers.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ForzaTechStudio.Services;
using ForzaTools.Bundles;

static class VlayAll
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    // Returns (layouts converted, vertex buffers converted).
    public static (int, int) Convert(ModelbinConversionService service, Bundle bundle, ForzaGameTarget target, ConversionResult result, string fileName, List<string> log)
    {
        var t = typeof(ModelbinConversionService);
        var findMain = t.GetMethod("FindMainVlayBlobIndex", Any)!;
        var resolve = t.GetMethod("TryResolveVertexLayoutBlob", Any)!;
        var convertLayout = t.GetMethod("ConvertVlayBlobData", Any)!;
        var convertVerb = t.GetMethod("ConvertVerbBlobData", Any)!;
        int main = (int)findMain.Invoke(null, new object[] { bundle })!;
        int layouts = 0, buffers = 0;
        var meshes = bundle.Blobs.Where(b => b.GetType().Name == "MeshBlob").ToList();
        for (int layoutIndex = 0; layoutIndex < 64; layoutIndex++)
        {
            if (layoutIndex == main) continue;
            var args = new object?[] { bundle, layoutIndex, null, null };
            if (!(bool)resolve.Invoke(null, args)!) break;
            var blob = (BundleBlob)args[3]!;
            var map = convertLayout.Invoke(service, new object[] { blob, target, result, fileName });
            if (map == null) continue;
            var mt = map.GetType();
            if (!(bool)mt.GetProperty("LayoutChanged")!.GetValue(map)!) continue;
            int newStride = (int)System.Convert.ToInt32(mt.GetProperty("NewSlot1Stride")!.GetValue(map));
            layouts++;
            var bufferIds = new HashSet<int>();
            foreach (var mesh in meshes)
            {
                var mesht = mesh.GetType();
                if ((int)mesht.GetProperty("VertexLayoutIndex")!.GetValue(mesh)! != layoutIndex) continue;
                if (mesht.GetProperty("VertexBuffers")!.GetValue(mesh) is not IEnumerable usages) continue;
                foreach (var usage in usages)
                {
                    var ut = usage.GetType();
                    if (System.Convert.ToInt32(ut.GetProperty("InputSlot")!.GetValue(usage)) != 1) continue;
                    ut.GetProperty("Stride")!.SetValue(usage, System.Convert.ChangeType(newStride, ut.GetProperty("Stride")!.PropertyType));
                    bufferIds.Add(unchecked((int)System.Convert.ToInt64(ut.GetProperty("Index")!.GetValue(usage))));
                }
            }
            foreach (var b in bundle.Blobs)
            {
                if (b.GetType().Name != "VertexBufferBlob" && !Tag(b.Tag).StartsWith("VerB", StringComparison.OrdinalIgnoreCase)) continue;
                int id = -1;
                foreach (var m in b.Metadatas)
                    if (m.GetType().Name == "IdentifierMetadata") id = unchecked((int)System.Convert.ToInt64(m.GetType().GetProperty("Id")!.GetValue(m)));
                if (!bufferIds.Contains(id)) continue;
                convertVerb.Invoke(null, new object[] { b, map, result });
                buffers++;
            }
            log.Add($"    layout {layoutIndex}: converted, {bufferIds.Count} vertex buffer(s), slot-1 stride {newStride}");
        }
        return (layouts, buffers);
    }

    static string Tag(uint tag) => new string(new[] { (char)(tag & 255), (char)(tag >> 8 & 255), (char)(tag >> 16 & 255), (char)(tag >> 24) });
}
