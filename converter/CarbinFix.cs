// Post-processing of the converted carbin: material index entries with Value 2 ("livery" in FH2/FM5:
// textures baked into the mesh) become plain materials (0), so FH3 draws them with their own textures
// instead of its design system.
using System;
using System.Collections;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using ForzaTools.CarScene;

static class CarbinFix
{
    public static (int models, int entries) LiveryToPlain(string carbinPath) => Rewrite(carbinPath, v => (v & 2) != 0 ? v & ~2L : (long?)null);

    // Diagnostic: entries with value 2 (decal zone) become 1 (main paint zone).
    public static (int models, int entries) ZoneTwoToOne(string carbinPath) => Rewrite(carbinPath, v => v == 2 ? 1L : (long?)null);

    static (int models, int entries) Rewrite(string carbinPath, Func<long, long?> map)
    {
        var carbin = new CarbinFile();
        carbin.Load(new MemoryStream(File.ReadAllBytes(carbinPath)));
        int models = 0, entries = 0;
        foreach (var model in Models(carbin.Scene))
        {
            var list = model.GetType().GetProperty("MaterialIndexes")!.GetValue(model) as IList;
            if (list == null) continue;
            int changed = 0;
            foreach (var entry in list)
            {
                var et = entry.GetType();
                var prop = et.GetProperty("Value");
                var field = et.GetField("Value");
                object? current = prop != null ? prop.GetValue(entry) : field?.GetValue(entry);
                if (current == null) continue;
                long value = Convert.ToInt64(current);
                long? mapped = map(value);
                if (mapped == null) continue;
                object replacement = Convert.ChangeType(mapped.Value, current.GetType());
                if (prop != null && prop.CanWrite) prop.SetValue(entry, replacement);
                else if (field != null) field.SetValue(entry, replacement);
                else continue;
                changed++;
            }
            if (changed > 0) { models++; entries += changed; }
        }
        using var m = new MemoryStream();
        carbin.Save(m);
        File.WriteAllBytes(carbinPath, m.ToArray());
        return (models, entries);
    }

    // The pack database may give a car another id than its FM5 carbin was built with (the Sun Drop DW12: carbin 1674,
    // database 9674). Upgrade ids (1674000 ...), their CarBodyId and the scene Ordinal are moved to the database id
    // so FH3 finds the part rows (wings, bumpers) the carbin names.
    public static int RemapCarId(string carbinPath, int newId)
    {
        var carbin = new CarbinFile();
        carbin.Load(new MemoryStream(File.ReadAllBytes(carbinPath)));
        var ordProp = carbin.Scene.GetType().GetProperty("Ordinal");
        if (ordProp == null) return 0;
        int oldId = Convert.ToInt32(ordProp.GetValue(carbin.Scene));
        if (oldId == newId) return 0;
        int changed = 0;
        long delta = (long)(newId - oldId) * 1000;
        object Cast(object like, long v) => Convert.ChangeType(v, like.GetType());
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>();
        stack.Push(carbin.Scene);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (o == null || o is string || o is ValueType || !seen.Add(o)) continue;
            var t = o.GetType();
            if (t.Name == "Scene" || t.Name == "Upgrade")
                foreach (var name in new[] { "Ordinal", "Id", "CarBodyId" })
                {
                    var prop = t.GetProperty(name);
                    if (prop == null || !prop.CanWrite) continue;
                    object? cur = prop.GetValue(o);
                    if (cur == null || cur is not IConvertible) continue;
                    long v = Convert.ToInt64(cur);
                    if (name == "Ordinal" && v == oldId) { prop.SetValue(o, Cast(cur, newId)); changed++; }
                    else if (name != "Ordinal" && v / 1000 == oldId) { prop.SetValue(o, Cast(cur, v + delta)); changed++; }
                }
            foreach (var p in t.GetProperties())
            {
                if (p.GetIndexParameters().Length > 0) continue;
                object? v;
                try { v = p.GetValue(o); } catch { continue; }
                if (v == null || v is string || v is ValueType) continue;
                if (p.Name == "UpgradeIds" && v is IList ids)
                {
                    for (int i = 0; i < ids.Count; i++)
                        if (ids[i] is IConvertible c && Convert.ToInt64(c) / 1000 == oldId) { ids[i] = Cast(ids[i]!, Convert.ToInt64(c) + delta); changed++; }
                    continue;
                }
                if (v is IEnumerable list && v is not byte[]) foreach (var item in list) { if (item != null) stack.Push(item); }
                else stack.Push(v);
            }
        }
        using var m = new MemoryStream();
        carbin.Save(m);
        File.WriteAllBytes(carbinPath, m.ToArray());
        return changed;
    }

    static IEnumerable<object> Models(object scene)
    {
        // Scene -> Parts/UpgradableParts -> Models (CarRenderModel), found generically.
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>();
        stack.Push(scene);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (o == null || o is string || o is ValueType || !seen.Add(o)) continue;
            if (o.GetType().Name == "CarRenderModel") { yield return o; continue; }
            foreach (var p in o.GetType().GetProperties())
            {
                if (p.GetIndexParameters().Length > 0) continue;
                object? v;
                try { v = p.GetValue(o); } catch { continue; }
                if (v == null || v is string || v is ValueType) continue;
                if (v is IEnumerable list && v is not byte[]) foreach (var item in list) { if (item != null) stack.Push(item); }
                else stack.Push(v);
            }
        }
    }
}
