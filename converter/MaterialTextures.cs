// Textures referenced by materialbins copied from the source game: those FH3 lacks are copied from the
// source game's library zips into the car's converted\ folder, and the material's texture paths repointed.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using ForzaTools.Bundles;

static class MaterialTextures
{
    class Library
    {
        public readonly Dictionary<string, (string zip, string entry)> Entries = new(StringComparer.OrdinalIgnoreCase);
        public Library(string root)
        {
            foreach (var (folder, prefix) in new[] { (@"media\cars\_library", @"Game:\Media\cars\_library\"), (@"media\_library", @"Game:\Media\_library\") })
            {
                string dir = Path.Combine(root, folder);
                if (!Directory.Exists(dir)) continue;
                foreach (var zip in Directory.GetFiles(dir, "*.zip"))
                {
                    string kind = Path.GetFileNameWithoutExtension(zip).Split('_')[0];   // Textures, Materials
                    try
                    {
                        using var archive = ZipFile.OpenRead(zip);
                        foreach (var e in archive.Entries)
                            Entries[prefix + kind + @"\" + e.FullName.Replace('/', '\\')] = (zip, e.FullName);
                    }
                    catch (InvalidDataException) { }
                }
            }
        }
        public bool Has(string gamePath) => Entries.ContainsKey(gamePath);
        public byte[]? Read(string gamePath)
        {
            if (!Entries.TryGetValue(gamePath, out var at)) return null;
            using var archive = ZipFile.OpenRead(at.zip);
            using var s = archive.GetEntry(at.entry)!.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
    }

    static Library? target, source;

    // First source-library texture whose file name starts with prefix: (game path, bytes), or null.
    public static (string gamePath, byte[] data)? FindSourceByPrefix(string sourceRoot, string prefix)
    {
        source ??= new Library(sourceRoot);
        foreach (var key in source.Entries.Keys)
            if (Path.GetFileName(key).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase))
                return (key, source.Read(key)!);
        return null;
    }

    // Returns the number of textures copied; rewrites the materialbin's texture paths in place.
    public static int Fix(string materialbin, string targetRoot, string sourceRoot, string carName, string convertedDir, List<string> log)
    {
        target ??= new Library(targetRoot);
        source ??= new Library(sourceRoot);
        var bundle = new Bundle();
        bundle.Load(new MemoryStream(File.ReadAllBytes(materialbin)));
        int copied = 0, changed = 0;
        foreach (var blob in bundle.Blobs)
        {
            var parameters = blob.GetType().GetProperty("Parameters")?.GetValue(blob) as System.Collections.IEnumerable;
            if (parameters == null) continue;
            foreach (var parameter in parameters)
            {
                var value = parameter.GetType().GetProperty("Value")?.GetValue(parameter);
                var pathProperty = value?.GetType().GetProperty("Path");
                if (pathProperty == null || pathProperty.PropertyType != typeof(string)) continue;
                string? path = pathProperty.GetValue(value) as string;
                if (string.IsNullOrEmpty(path) || target.Has(path)) continue;
                string name = Path.GetFileName(path);
                string destination = Path.Combine(convertedDir, name);
                if (!File.Exists(destination))
                {
                    var data = source.Read(path);
                    if (data == null) { log.Add($"    {Path.GetFileName(materialbin)}: texture not in source game either: {path}"); continue; }
                    Directory.CreateDirectory(convertedDir);
                    File.WriteAllBytes(destination, data);
                    copied++;
                }
                pathProperty.SetValue(value, $@"Game:\Media\cars\{carName}\converted\{name}");
                changed++;
            }
        }
        if (changed > 0)
        {
            using var m = new MemoryStream();
            bundle.SerializeConverted(m);
            File.WriteAllBytes(materialbin, m.ToArray());
        }
        return copied;
    }
}
