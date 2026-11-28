// FM5/FH2 "mask" decals: a carpaint_livery slot with only an opacity texture (0x66e53f62, BC4 mask) tinted
// by the slot colour (0x14a502). FH3's livery shader has no such mode (the DW12 sponsor logos came out as
// solid white panels), so each mask is baked into a real decal texture: RGB = tint, alpha = mask, written
// as a PC-format R8G8B8A8 (premultiplied) swatchbin into the car's converted\ folder and set as the slot's colour texture
// (0x10350bbc). LiveryParams then makes the slot a full-colour decal and LiveryOpacity replaces the mask
// parameter with FH3's default gloss map.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ForzaTechStudio.Services;
using ForzaTools.Bundles;

static class MaskBake
{
    const uint DiffuseHash = 0x10350bbc, OpacityHash = 0x66e53f62, ColorHash = 0x14a502, SolidHash = 0x78004a9c;
    static readonly SwatchbinConversionService Swatches = new();
    public static int Apply(Bundle bundle, Func<string, byte[]?> textureBytes, string convertedDir, string carName, List<string> log)
    {
        int baked = 0;
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            bool livery = false; IList? parameters = null;
            foreach (var b in inner.Blobs)
            {
                if (b.GetType().GetProperty("Path")?.GetValue(b) is string path && path.EndsWith(@"\carpaint_livery.materialbin", StringComparison.OrdinalIgnoreCase)) livery = true;
                if (b.GetType().GetProperty("Parameters")?.GetValue(b) is IList list) parameters = list;
            }
            if (!livery || parameters == null) continue;
            object? opacity = null, color = null, existingDiffuse = null, anyTexture = null;
            bool solid = false;
            foreach (var p in parameters)
            {
                uint hash = Convert.ToUInt32(p.GetType().GetProperty("NameHash")!.GetValue(p));
                if (hash == DiffuseHash) existingDiffuse = p;
                else if (hash == OpacityHash) opacity = p;
                else if (hash == ColorHash) color = p;
                else if (hash == SolidHash) solid = string.Equals(p.GetType().GetProperty("Value")!.GetValue(p)?.ToString(), "True", StringComparison.OrdinalIgnoreCase);
                if (p.GetType().GetProperty("Type")?.GetValue(p)?.ToString() == "Texture2D") anyTexture = p;
            }
            if (opacity == null && existingDiffuse == null)
            {
                // FM5 solid fill: no texture, the slot colour with the solid switch on (the DW12's white wing
                // endplates). FH3 draws such a slot black, so it gets a 4x4 opaque texture of that colour.
                if (!solid || color == null) { log.Add($"    untextured livery slot left alone: solid={solid} colour={(color != null)} params={parameters.Count}"); continue; }
                var template = anyTexture ?? FindTextureParameter(bundle);
                if (template == null || color.GetType().GetProperty("Value")!.GetValue(color) is not System.Numerics.Vector4 fill) continue;
                byte fr = Channel(fill.X), fg = Channel(fill.Y), fb = Channel(fill.Z);
                string fillName = $"fill_{fr:x2}{fg:x2}{fb:x2}.swatchbin";
                Directory.CreateDirectory(convertedDir);
                string fillFile = Path.Combine(convertedDir, fillName);
                if (!File.Exists(fillFile)) File.WriteAllBytes(fillFile, BuildTint(4, 4, new byte[16].Select(_ => (byte)255).ToArray(), fr, fg, fb));
                var tt = template.GetType();
                var fillParam = Activator.CreateInstance(tt)!;
                foreach (var prop in tt.GetProperties())
                    if (prop.CanWrite && prop.GetIndexParameters().Length == 0) prop.SetValue(fillParam, prop.GetValue(template));
                tt.GetProperty("NameHash")!.SetValue(fillParam, DiffuseHash);
                var tv = tt.GetProperty("Value")!.GetValue(template);
                string fillPath = $@"Game:\media\cars\{carName}\converted\{fillName}";
                object fillValue;
                if (tv is string) fillValue = fillPath;
                else { fillValue = Activator.CreateInstance(tv!.GetType())!; tv.GetType().GetProperty("Path")!.SetValue(fillValue, fillPath); }
                tt.GetProperty("Value")!.SetValue(fillParam, fillValue);
                parameters.Insert(0, fillParam);
                baked++;
                log.Add($"    solid livery fill baked: ({fr},{fg},{fb}) -> {fillName}");
                continue;
            }
            string? opacityNow = null;
            if (opacity != null)
            {
                var ov = opacity.GetType().GetProperty("Value")!.GetValue(opacity);
                opacityNow = ov is string os ? os : ov?.GetType().GetProperty("Path")?.GetValue(ov)?.ToString();
            }
            bool realMask = opacityNow != null && opacityNow.Contains("_opac", StringComparison.OrdinalIgnoreCase);
            if (opacity == null) continue;
            var pt = opacity.GetType();
            // FH3's own full-colour decals: colour texture in 0x10350bbc, FM5's opacity mask stays in 0x66e53f62.
            // Mask-only slots get a flat texture of their tint colour as the colour texture.
            if (existingDiffuse != null)
            {
                // A colour texture with an FM5 mask and no FM5 colour parameter (the Sun Drop DW12's DHL panels): FH3's
                // mask layout would paint it in the default white tint. A flat tile gives its colour as the tint; a
                // real sheet is baked with its mask into one straight-alpha texture, drawn as FH3's plain decal.
                if (color == null && opacity != null)
                {
                    var ev0 = pt.GetProperty("Value")!.GetValue(existingDiffuse);
                    string? sheet0 = ev0 is string es0 ? es0 : ev0?.GetType().GetProperty("Path")?.GetValue(ev0)?.ToString();
                    var ov0 = pt.GetProperty("Value")!.GetValue(opacity);
                    string? mask0 = ov0 is string os0 ? os0 : ov0?.GetType().GetProperty("Path")?.GetValue(ov0)?.ToString();
                    var sheetBytes0 = string.IsNullOrEmpty(sheet0) ? null : textureBytes(sheet0);
                    var maskBytes1 = string.IsNullOrEmpty(mask0) || !mask0.Contains("_opac", StringComparison.OrdinalIgnoreCase) ? null : textureBytes(mask0);
                    if (sheetBytes0 != null && maskBytes1 != null)
                    {
                        try
                        {
                            var flat = TileColour(sheetBytes0);
                            if (flat != null)
                            {
                                var cp = Activator.CreateInstance(pt)!;
                                foreach (var prop in pt.GetProperties())
                                    if (prop.CanWrite && prop.GetIndexParameters().Length == 0) prop.SetValue(cp, prop.GetValue(existingDiffuse));
                                pt.GetProperty("NameHash")!.SetValue(cp, ColorHash);
                                var typeProp = pt.GetProperty("Type")!;
                                typeProp.SetValue(cp, Enum.Parse(typeProp.PropertyType, "Color"));
                                pt.GetProperty("Value")!.SetValue(cp, new System.Numerics.Vector4(flat.Value.X, flat.Value.Y, flat.Value.Z, 1f));
                                parameters.Add(cp);
                                baked++;
                                log.Add($"    flat colour tile {Path.GetFileName(sheet0)}: its colour set as the decal tint");
                            }
                            else
                            {
                                string? combined = Combine(sheetBytes0, maskBytes1, sheet0!, convertedDir, carName, log);
                                if (combined != null)
                                {
                                    if (ev0 is string) pt.GetProperty("Value")!.SetValue(existingDiffuse, combined);
                                    else ev0!.GetType().GetProperty("Path")!.SetValue(ev0, combined);
                                    parameters.Remove(opacity);   // alpha now lives in the colour texture
                                    baked++;
                                }
                            }
                        }
                        catch (Exception e) { log.Add($"    colour sheet {Path.GetFileName(sheet0)}: {e.GetType().Name}: {e.Message}"); }
                    }
                }
                continue;
            }
            var tintP = new System.Numerics.Vector4(1f, 1f, 1f, 1f);
            if (color != null && color.GetType().GetProperty("Value")!.GetValue(color) is System.Numerics.Vector4 v0) tintP = v0;
            byte pr = Channel(tintP.X), pg = Channel(tintP.Y), pb = Channel(tintP.Z);
            string pName = $"fill_{pr:x2}{pg:x2}{pb:x2}.swatchbin";
            Directory.CreateDirectory(convertedDir);
            string pFile = Path.Combine(convertedDir, pName);
            if (!File.Exists(pFile)) File.WriteAllBytes(pFile, BuildTint(4, 4, new byte[16].Select(_ => (byte)255).ToArray(), pr, pg, pb));
            var po = pt.GetProperty("Value")!.GetValue(opacity);
            string pPath = $@"Game:\media\cars\{carName}\converted\{pName}";
            object pValue;
            if (po is string) pValue = pPath;
            else { pValue = Activator.CreateInstance(po!.GetType())!; po.GetType().GetProperty("Path")!.SetValue(pValue, pPath); }
            var pd = Activator.CreateInstance(pt)!;
            foreach (var prop in pt.GetProperties())
                if (prop.CanWrite && prop.GetIndexParameters().Length == 0) prop.SetValue(pd, prop.GetValue(opacity));
            pt.GetProperty("NameHash")!.SetValue(pd, DiffuseHash);
            pt.GetProperty("Value")!.SetValue(pd, pValue);
            parameters.Insert(0, pd);
            baked++;
            log.Add($"    mask-only slot: flat colour texture ({pr},{pg},{pb}) + FM5 mask kept as opacity -> {pName}");
            continue;
        
        }
        return baked;
    }

    // Linear RGB of a tiny flat colour tile (<= 32 px): BC7 blocks give the mean of their endpoints (enough for a
    // solid colour), uncompressed RGBA8 gives the first texel. null for anything else.
    static System.Numerics.Vector4? TileColour(byte[] swatchbin)
    {
        var info = Swatches.LoadInfo(new MemoryStream(swatchbin));
        var t = info.GetType();
        int width = Convert.ToInt32(t.GetProperty("Width")!.GetValue(info)), height = Convert.ToInt32(t.GetProperty("Height")!.GetValue(info));
        if (width > 32 || height > 32) return null;
        uint format = Convert.ToUInt32(t.GetProperty("DxgiFormat")!.GetValue(info));
        var dds = Swatches.GetRenderReadyDdsData(info);
        int at = 4 + 124 + (dds[84] == 'D' && dds[85] == 'X' && dds[86] == '1' && dds[87] == '0' ? 20 : 0);
        float r, g, b;
        bool srgb;
        if (format == 28 || format == 29) { r = dds[at]; g = dds[at + 1]; b = dds[at + 2]; srgb = format == 29; }
        else if (format == 98 || format == 99)
        {
            int bit = 0;
            int Read(int n) { int v = 0; for (int i = 0; i < n; i++, bit++) v |= ((dds[at + (bit >> 3)] >> (bit & 7)) & 1) << i; return v; }
            int mode = 0; while (mode < 8 && Read(1) == 0) mode++;
            if (mode == 8) return null;
            int[] partitionBits = { 4, 6, 6, 6, 0, 0, 0, 6 }, endpoints = { 6, 4, 6, 4, 2, 2, 2, 4 }, colourBits = { 4, 6, 5, 7, 5, 7, 7, 5 }, alphaBits = { 0, 0, 0, 0, 6, 8, 7, 5 };
            Read(partitionBits[mode]);
            int rotation = mode == 4 || mode == 5 ? Read(2) : 0;
            if (mode == 4) Read(1);
            int n = endpoints[mode];
            var sum = new float[4];
            for (int c = 0; c < 3; c++) for (int e = 0; e < n; e++) sum[c] += Read(colourBits[mode]) * 255f / ((1 << colourBits[mode]) - 1);
            if (alphaBits[mode] > 0) for (int e = 0; e < n; e++) sum[3] += Read(alphaBits[mode]) * 255f / ((1 << alphaBits[mode]) - 1);
            for (int c = 0; c < 4; c++) sum[c] /= n;
            if (rotation > 0) { float tmp = sum[rotation - 1]; sum[rotation - 1] = sum[3]; sum[3] = tmp; }
            r = sum[0]; g = sum[1]; b = sum[2]; srgb = format == 99;
        }
        else return null;
        float L(float c) => srgb ? MathF.Pow(c / 255f, 2.2f) : c / 255f;
        return new System.Numerics.Vector4(L(r), L(g), L(b), 1f);
    }

    // Any Texture2D parameter in the model, as a template for new texture parameters.
    static object? FindTextureParameter(Bundle bundle)
    {
        foreach (var blob in bundle.Blobs)
        {
            if (blob.GetType().GetProperty("Bundle")?.GetValue(blob) is not Bundle inner) continue;
            foreach (var b in inner.Blobs)
                if (b.GetType().GetProperty("Parameters")?.GetValue(b) is IList list)
                    foreach (var p in list)
                        if (p.GetType().GetProperty("Type")?.GetValue(p)?.ToString() == "Texture2D") return p;
        }
        return null;
    }


    static readonly Dictionary<string, string> Combined = new(StringComparer.OrdinalIgnoreCase);

    // Colour sheet x FM5 mask -> one premultiplied RGBA8 swatchbin; returns its game path. Cached per pair.
    static string? Combine(byte[] diffuseSwatchbin, byte[] maskSwatchbin, string diffusePath, string convertedDir, string carName, List<string> log)
    {
        var info = Swatches.LoadInfo(new MemoryStream(diffuseSwatchbin));
        var t = info.GetType();
        int width = Convert.ToInt32(t.GetProperty("Width")!.GetValue(info)), height = Convert.ToInt32(t.GetProperty("Height")!.GetValue(info));
        uint format = Convert.ToUInt32(t.GetProperty("DxgiFormat")!.GetValue(info));
        var dds = Swatches.GetRenderReadyDdsData(info);
        int at = 4 + 124 + (dds[84] == 'D' && dds[85] == 'X' && dds[86] == '1' && dds[87] == '0' ? 20 : 0);
        int count = width * height;
        var colour = new byte[count * 4];
        bool srgb = false;
        if (format == 28 || format == 29) { Array.Copy(dds, at, colour, 0, colour.Length); srgb = format == 29; }
        else
        {
            BCnEncoder.Shared.CompressionFormat cf = format switch
            {
                98 or 99 => BCnEncoder.Shared.CompressionFormat.Bc7,
                71 or 72 => BCnEncoder.Shared.CompressionFormat.Bc1,
                77 or 78 => BCnEncoder.Shared.CompressionFormat.Bc3,
                _ => BCnEncoder.Shared.CompressionFormat.Unknown,
            };
            if (cf == BCnEncoder.Shared.CompressionFormat.Unknown) { log.Add($"    colour sheet {Path.GetFileName(diffusePath)}: DXGI format {format} not supported"); return null; }
            var block = new byte[dds.Length - at];
            Array.Copy(dds, at, block, 0, block.Length);
            var pixels = new BCnEncoder.Decoder.BcDecoder().DecodeRaw(block, width, height, cf);
            for (int i = 0; i < count; i++) { colour[i * 4] = pixels[i].r; colour[i * 4 + 1] = pixels[i].g; colour[i * 4 + 2] = pixels[i].b; colour[i * 4 + 3] = pixels[i].a; }
            srgb = format == 99 || format == 72 || format == 78;
        }
        var mask = DecodeMask(maskSwatchbin, out int mw, out int mh);
        if (mask == null) { log.Add($"    colour sheet {Path.GetFileName(diffusePath)}: mask not BC4/R8"); return null; }
        string key = diffusePath + "|" + mw + "x" + mh;
        if (Combined.TryGetValue(key + "|" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(mask)), out var done)) return done;
        // Straight (non-premultiplied) sRGB colour and alpha, stored as BC7 like FH3's own decal textures.
        var lut = new byte[256];
        for (int i = 0; i < 256; i++) lut[i] = srgb ? (byte)i : (byte)Math.Clamp((int)MathF.Round(MathF.Pow(i / 255f, 1f / 2.2f) * 255f), 0, 255);
        var rgba = new byte[count * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                int m = mask[Math.Min(mh - 1, y * mh / height) * mw + Math.Min(mw - 1, x * mw / width)];
                rgba[i * 4] = lut[colour[i * 4]];
                rgba[i * 4 + 1] = lut[colour[i * 4 + 1]];
                rgba[i * 4 + 2] = lut[colour[i * 4 + 2]];
                rgba[i * 4 + 3] = (byte)(colour[i * 4 + 3] * m / 255);
            }
        string stem = Path.GetFileNameWithoutExtension(diffusePath);
        int guidAt = stem.LastIndexOf('_');
        string name = $"{(guidAt > 0 ? stem[..guidAt] : stem)}_x_mask_{Guid.NewGuid():N}".ToLowerInvariant() + ".swatchbin";
        Directory.CreateDirectory(convertedDir);
        File.WriteAllBytes(Path.Combine(convertedDir, name), BuildBc7(width, height, rgba));
        string gamePath = $@"Game:\media\cars\{carName}\converted\{name}";
        Combined[key + "|" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(mask))] = gamePath;
        log.Add($"    colour sheet x mask baked: {Path.GetFileName(diffusePath)} ({width}x{height}) -> {name}");
        return gamePath;
    }

    // BuildRgba8 for ready-made premultiplied pixels: full mip chain by box filter.
    static byte[] BuildRgba8Raw(int width, int height, byte[] rgba)
    {
        // reuse the writer: BuildRgba8 premultiplies a tint by an alpha plane, so rebuild its mip chain here instead
        return BuildSwatch(width, height, rgba);
    }

    static byte[] BuildSwatch(int width, int height, byte[] baseRgba)
    {
        var mips = new List<(int w, int h, byte[] rgba)>();
        var cur = baseRgba; int w = width, h = height;
        while (true)
        {
            mips.Add((w, h, cur));
            if (w == 1 && h == 1) break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1), y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                    for (int c = 0; c < 4; c++)
                        next[(y * nw + x) * 4 + c] = (byte)((cur[(y0 * w + x0) * 4 + c] + cur[(y0 * w + x1) * 4 + c] + cur[(y1 * w + x0) * 4 + c] + cur[(y1 * w + x1) * 4 + c] + 2) / 4);
                }
            cur = next; w = nw; h = nh;
        }
        return WriteSwatch(width, height, mips);
    }

    // Tint colour (linear bytes) with an alpha plane -> BC7 swatchbin, straight alpha, sRGB colour.
    static byte[] BuildTint(int width, int height, byte[] alpha, byte r, byte g, byte b)
    {
        byte S(byte v) => (byte)Math.Clamp((int)MathF.Round(MathF.Pow(v / 255f, 1f / 2.2f) * 255f), 0, 255);
        byte sr = S(r), sg = S(g), sb = S(b);
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++) { rgba[i * 4] = sr; rgba[i * 4 + 1] = sg; rgba[i * 4 + 2] = sb; rgba[i * 4 + 3] = alpha[i]; }
        return BuildBc7(width, height, rgba);
    }

    // RGBA8 (straight alpha, sRGB) -> PC swatchbin, BC7_UNORM_SRGB with a full mip chain, laid out like the
    // studio's own PC conversion of FH3's BC7 decals.
    public static byte[] BuildBc7Public(int width, int height, byte[] rgba, bool srgb) => BuildBc7(width, height, rgba, srgb);
    static byte[] BuildBc7(int width, int height, byte[] rgba, bool srgb = true)
    {
        var encoder = new BCnEncoder.Encoder.BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = true;
        encoder.OutputOptions.Quality = BCnEncoder.Encoder.CompressionQuality.Fast;
        encoder.OutputOptions.Format = BCnEncoder.Shared.CompressionFormat.Bc7;
        byte[][] blocks = encoder.EncodeToRawBytes(rgba, width, height, BCnEncoder.Encoder.PixelFormat.Rgba32);
        var mips = new List<(int w, int h, byte[] rgba)>();
        int w = width, h = height;
        foreach (var data in blocks) { mips.Add((w, h, data)); w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
        return WriteSwatch(width, height, mips, 9, srgb);
    }

    static byte Channel(float linear) => (byte)Math.Clamp((int)MathF.Round(linear * 255f), 0, 255);

    // The mask's top mip as one byte per pixel (BC4 or R8 textures), or null for other formats.
    static byte[]? DecodeMask(byte[] swatchbin, out int width, out int height)
    {
        var info = Swatches.LoadInfo(new MemoryStream(swatchbin));
        var t = info.GetType();
        width = Convert.ToInt32(t.GetProperty("Width")!.GetValue(info));
        height = Convert.ToInt32(t.GetProperty("Height")!.GetValue(info));
        uint format = Convert.ToUInt32(t.GetProperty("DxgiFormat")!.GetValue(info));
        var dds = Swatches.GetRenderReadyDdsData(info);
        int dataAt = 4 + 124 + (dds[84] == 'D' && dds[85] == 'X' && dds[86] == '1' && dds[87] == '0' ? 20 : 0);
        var mask = new byte[width * height];
        if (format == 61) { Array.Copy(dds, dataAt, mask, 0, mask.Length); return mask; } // R8_UNORM
        if (format != 80 && format != 79) return null; // BC4_UNORM / BC4_TYPELESS
        int blocksX = (width + 3) / 4, blocksY = (height + 3) / 4;
        var palette = new byte[8];
        for (int by = 0; by < blocksY; by++)
            for (int bx = 0; bx < blocksX; bx++)
            {
                int at = dataAt + (by * blocksX + bx) * 8;
                int a0 = dds[at], a1 = dds[at + 1];
                palette[0] = (byte)a0; palette[1] = (byte)a1;
                if (a0 > a1) for (int i = 1; i <= 6; i++) palette[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
                else { for (int i = 1; i <= 4; i++) palette[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); palette[6] = 0; palette[7] = 255; }
                ulong bits = 0;
                for (int i = 0; i < 6; i++) bits |= (ulong)dds[at + 2 + i] << (8 * i);
                for (int py = 0; py < 4; py++)
                    for (int px = 0; px < 4; px++)
                    {
                        int x = bx * 4 + px, y = by * 4 + py;
                        int index = (int)((bits >> (3 * (py * 4 + px))) & 7);
                        if (x < width && y < height) mask[y * width + x] = palette[index];
                    }
            }
        return mask;
    }

    // PC-format swatchbin, R8G8B8A8_UNORM (linear), full mip chain, as the studio writes them.
    static byte[] BuildRgba8(int width, int height, byte[] alpha, byte r, byte g, byte b)
    {
        var mips = new List<(int w, int h, byte[] rgba)>();
        var a = alpha; int w = width, h = height;
        while (true)
        {
            var rgba = new byte[w * h * 4];
            // Premultiplied: FH3 blends decals as src.rgb + dst * (1 - src.a), so transparent texels must be black
            // (an unpremultiplied bake drew every panel in the solid tint).
            for (int i = 0; i < w * h; i++) { int m = a[i]; rgba[i * 4] = (byte)((r * m + 127) / 255); rgba[i * 4 + 1] = (byte)((g * m + 127) / 255); rgba[i * 4 + 2] = (byte)((b * m + 127) / 255); rgba[i * 4 + 3] = (byte)m; }
            mips.Add((w, h, rgba));
            if (w == 1 && h == 1) break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var na = new byte[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1), y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                    na[y * nw + x] = (byte)((a[y0 * w + x0] + a[y0 * w + x1] + a[y1 * w + x0] + a[y1 * w + x1] + 2) / 4);
                }
            a = na; w = nw; h = nh;
        }
        return WriteSwatch(width, height, mips);
    }

    static byte[] WriteSwatch(int width, int height, List<(int w, int h, byte[] rgba)> mips, uint format = 13, bool srgb = false)
    {
        int dataOffset = 128 + 12 * mips.Count, dataSize = 0;
        foreach (var m in mips) dataSize += m.rgba.Length;
        var file = new byte[dataOffset + dataSize];
        void U32(int at, uint v) { file[at] = (byte)v; file[at + 1] = (byte)(v >> 8); file[at + 2] = (byte)(v >> 16); file[at + 3] = (byte)(v >> 24); }
        void U16(int at, ushort v) { file[at] = (byte)v; file[at + 1] = (byte)(v >> 8); }
        file[0] = (byte)'b'; file[1] = (byte)'u'; file[2] = (byte)'r'; file[3] = (byte)'G'; file[4] = 1; file[5] = 1;
        U32(8, (uint)dataOffset); U32(12, (uint)file.Length); U32(16, 1);
        file[20] = (byte)'B'; file[21] = (byte)'C'; file[22] = (byte)'X'; file[23] = (byte)'T'; file[26] = 1;
        U32(28, 0x2c); U32(32, (uint)dataOffset); U32(36, (uint)dataSize); U32(40, (uint)dataSize);
        file[44] = (byte)'H'; file[45] = (byte)'C'; file[46] = (byte)'X'; file[47] = (byte)'T';
        U16(48, (ushort)((dataOffset - 52) * 16)); file[50] = 8;
        U32(52, 0x38); U32(56, 0x50);
        Guid.NewGuid().ToByteArray().CopyTo(file, 60);
        U32(76, (uint)width); U32(80, (uint)height); U32(84, 1); U16(88, 1); U16(90, (ushort)mips.Count);
        U32(108, 0x40); U32(112, 0x44); U32(116, format); U32(120, 0x4c); U32(124, 0xffffffff);
        if (srgb) U32(100, 1);
        int record = 128, offset = 0;
        for (int i = 0; i < mips.Count; i++, record += 12)
        {
            U32(record, (uint)mips[i].rgba.Length); U32(record + 4, (uint)offset);
            U32(record + 8, i + 1 < mips.Count ? (uint)(record + 12 - 48) : 0xffffffff);
            mips[i].rgba.CopyTo(file, dataOffset + offset);
            offset += mips[i].rgba.Length;
        }
        return file;
    }
}
