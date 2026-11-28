// User-facing commands of fh3cars.exe: whole-mod conversions that chain the car converter with the
// tyre overrides and the zip manifest.
//
//   fh3cars pack <pack folder> <new mod folder>          FH2-format pack (FM5 cars etc.) -> FH3 mod
//   fh3cars fh2 <new mod folder> <car names...>           Forza Horizon 2 cars -> FH3 mod (--all-missing)
//   fh3cars tyres <mod folder>                            convert FH3's FH2-format tyre assets into the mod
//   fh3cars manifest <mod folder>                         write media\zipmanifest.xml for the mod's zips
//   fh3cars car <in.zip> <out.zip>                        a single car zip
// Options: --fh3 <FH3 Mount folder> --fh2 <FH2 Mount folder> --studio <ForzaTech Studio folder>
//          --id <mod id> --name <mod name> --author <name>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

static class Pipeline
{
    static readonly string[] OldTyres = { "tire_OW_F1", "tire_f1", "tire_OW_drag", "tire_drag", "tire_OW_c", "tire_OW_WhiteWall" };

    public static int Commands(string[] args)
    {
        var options = new Dictionary<string, string>();
        var positional = new List<string>();
        bool allMissing = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--all-missing") allMissing = true;
            else if (args[i].StartsWith("--") && i + 1 < args.Length) options[args[i].Substring(2)] = args[++i];
            else positional.Add(args[i]);
        }
        string command = positional.Count > 0 ? positional[0] : "help";
        if (options.TryGetValue("studio", out var studio)) Program.Studio = studio;
        if (options.TryGetValue("fh3", out var fh3)) Program.Fh3Root = MaterialMap.Fh3Root = fh3;
        string fh2 = options.TryGetValue("fh2", out var f2) ? f2 : Program.DefaultFh2Root();
        if (options.TryGetValue("driver-donor", out var donor)) Program.DriverDonor = donor;
        if (options.TryGetValue("driver-recline", out var recline)) { Program.DriverRecline = float.Parse(recline, System.Globalization.CultureInfo.InvariantCulture); Program.DriverReclineSet = true; }
        if (options.TryGetValue("car-id", out var cid)) Program.CarIdOverride = int.Parse(cid);
        if (options.TryGetValue("hands-spread", out var hs)) Program.HandsSpread = float.Parse(hs, System.Globalization.CultureInfo.InvariantCulture);
        if (options.TryGetValue("hands-lower", out var hl)) { Program.HandsLower = float.Parse(hl, System.Globalization.CultureInfo.InvariantCulture); Program.HandsLowerSet = true; }
        if (options.TryGetValue("driver-scale", out var scale)) { Program.DriverScale = float.Parse(scale, System.Globalization.CultureInfo.InvariantCulture); Program.DriverScaleSet = true; }
        if (options.TryGetValue("driver-raise", out var raise)) { Program.DriverRaise = float.Parse(raise, System.Globalization.CultureInfo.InvariantCulture); Program.DriverRaiseSet = true; }
        try
        {
            switch (command)
            {
                case "pack": Require(positional, 3, "pack <pack folder> <new mod folder>"); return Pack(positional[1], positional[2], fh2);
                case "fh2": Require(positional, 2, "fh2 <new mod folder> <car names...> or --all-missing"); return Fh2(positional[1], positional.Skip(2), allMissing, fh2, options);
                case "tyres": Require(positional, 2, "tyres <mod folder>"); Tyres(positional[1]); return 0;
                case "stripped": Require(positional, 3, "stripped <pack media/stripped> <mod media/stripped>"); ConvertStripped(positional[1], positional[2]); return 0;
                case "manifest": Require(positional, 2, "manifest <mod folder>"); Manifest(positional[1]); return 0;
                case "car": Require(positional, 3, "car <in.zip> <out.zip>"); return Program.Run(positional[1], positional[2], fh2);
                default: Console.WriteLine(Help); return command == "help" ? 0 : 1;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("ERROR: " + e.Message);
            return 1;
        }
    }

    const string Help = @"fh3cars - converts Forza Horizon 2 / Forza Motorsport 5 cars for Forza Horizon 3 (Extra Options)

  fh3cars pack ""<pack folder>"" ""<new mod folder>""      an FH2-format car pack -> FH3 mod
  fh3cars fh2 ""<new mod folder>"" CAR1 CAR2 ...          Forza Horizon 2 cars -> FH3 mod (or --all-missing)
  fh3cars tyres ""<mod folder>""                         FH3's old tyre assets converted into the mod
  fh3cars manifest ""<mod folder>""                      media\zipmanifest.xml for the mod's zips
  fh3cars car ""<in.zip>"" ""<out.zip>""                   one car zip

Options: --fh3 ""<FH3 Mount folder>""  --fh2 ""<FH2 Mount folder>""  --studio ""<ForzaTech Studio folder>""
         --id <mod id>  --name ""<mod name>""  --author <name>
         --driver-raise <metres>    move the borrowed driver up (or down with a negative value)
         --driver-scale <factor>    shrink the driver (e.g. 0.85) for cars with a shallow cockpit
         --driver-recline <degrees> lean the driver back (e.g. 25) for formula cars
         --car-id <number>          the car's id in the pack database when it differs from the carbin's (moves the upgrade ids)
         --hands-spread <metres>    move the hands outward toward the wheel's side grips (e.g. 0.04)
         --hands-lower <metres>     pitch the arms down so only the hands move (e.g. 0.03)
         --driver-donor <FH3 car>   whose driver animations to borrow (default BAC_Mono_14 for centred
                                    seats, ARI_Atom_13 right-hand drive, FOR_Mustang_15 otherwise)
Needs ForzaTech Studio installed. Mod folder names must not contain spaces.";

    static void Require(List<string> positional, int count, string usage)
    {
        if (positional.Count < count) throw new ArgumentException("usage: fh3cars " + usage);
    }

    static void CheckPaths(string modFolder)
    {
        if (Path.GetFileName(Path.TrimEndingDirectorySeparator(modFolder)).Contains(' '))
            throw new ArgumentException("the mod folder name must not contain spaces (FH3 cannot see new files under such paths)");
        if (!Directory.Exists(Path.Combine(Program.Fh3Root, "media")))
            throw new ArgumentException("FH3 game folder not found at " + Program.Fh3Root + " (pass --fh3 \"<Mount folder containing media>\")");
        if (!File.Exists(Path.Combine(Program.Studio, "ForzaTech Studio.dll")))
            throw new ArgumentException("ForzaTech Studio not found at " + Program.Studio + " (pass --studio \"<its folder>\")");
    }

    static int Pack(string pack, string mod, string fh2)
    {
        CheckPaths(mod);
        Directory.CreateDirectory(mod);
        foreach (var file in new[] { "mod.json", "database.json", "strings.json" })
            if (File.Exists(Path.Combine(pack, file))) File.Copy(Path.Combine(pack, file), Path.Combine(mod, file), true);
            else if (file != "strings.json") throw new ArgumentException(file + " not found in " + pack + " (is this an FH2 car pack?)");
        MarkFh3Cars(Path.Combine(mod, "mod.json"));
        string stripped = Path.Combine(pack, "media", "stripped");
        if (Directory.Exists(stripped)) ConvertStripped(stripped, Path.Combine(mod, "media", "stripped"));
        string cars = Path.Combine(pack, "media", "cars");
        var zips = Directory.Exists(cars) ? Directory.GetFiles(cars, "*.zip") : Array.Empty<string>();
        if (zips.Length == 0) throw new ArgumentException("no car zips in " + cars);
        Directory.CreateDirectory(Path.Combine(mod, "media", "cars"));
        int failed = 0;
        foreach (var zip in zips.OrderBy(z => z))
        {
            Console.WriteLine("== " + Path.GetFileName(zip));
            if (Program.Run(zip, Path.Combine(mod, "media", "cars", Path.GetFileName(zip)), fh2) != 0) failed++;
        }
        Tyres(mod);
        Manifest(mod);
        Console.WriteLine(failed == 0 ? "done: " + zips.Length + " cars in " + mod : "done with " + failed + " failed cars");
        return failed == 0 ? 0 : 1;
    }

    static int Fh2(string mod, IEnumerable<string> cars, bool allMissing, string fh2, Dictionary<string, string> options)
    {
        CheckPaths(mod);
        if (!Directory.Exists(Path.Combine(fh2, "media"))) throw new ArgumentException("FH2 game folder not found at " + fh2 + " (pass --fh2 \"<Mount folder containing media>\")");
        var names = Fh2Export.Export(fh2, Program.Fh3Root, mod, cars, allMissing,
            options.GetValueOrDefault("id", "fh2-cars"), options.GetValueOrDefault("name", "FH2 Cars"), options.GetValueOrDefault("author", ""));
        Directory.CreateDirectory(Path.Combine(mod, "media", "cars"));
        int failed = 0;
        foreach (var name in names)
        {
            string zip = Path.Combine(fh2, "media", "cars", name + ".zip");
            if (!File.Exists(zip)) { Console.WriteLine("  no zip for " + name); failed++; continue; }
            Console.WriteLine("== " + name);
            if (Program.Run(zip, Path.Combine(mod, "media", "cars", name + ".zip"), fh2) != 0) failed++;
        }
        Tyres(mod);
        Manifest(mod);
        Console.WriteLine(failed == 0 ? "done: " + names.Count + " cars in " + mod : "done with " + failed + " failed cars");
        return failed == 0 ? 0 : 1;
    }

    // "fh3_cars": true in mod.json tells Extra Options that the mod's car zips are in FH3's format, so it
    // lists them in the zip manifest (unconverted FH2/FM5 zips would hang the game).
    public static void MarkFh3Cars(string modJson)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(modJson)) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
        node["fh3_cars"] = true;
        File.WriteAllText(modJson, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
    }

    public static void Tyres(string mod)
    {
        string folder = Path.Combine(mod, "media", "cars", "_library", "scene", "tires");
        Directory.CreateDirectory(folder);
        foreach (var name in OldTyres)
        {
            string src = Path.Combine(Program.Fh3Root, "media", "cars", "_library", "scene", "tires", name + ".zip");
            if (!File.Exists(src)) continue;
            Console.WriteLine("== tyre " + name);
            Program.Run(src, Path.Combine(folder, name + ".zip"), "-");
        }
    }

    // FH3 mounts only the zips listed in media\zipmanifest.xml. The mod gets a copy of FH3's list with its
    // own zips added (entries of zips it overrides, like the tyres, replaced).
    public static void Manifest(string mod)
    {
        string media = Path.Combine(mod, "media");
        string text = File.ReadAllText(Path.Combine(Program.Fh3Root, "media", "zipmanifest.xml"), Encoding.UTF8);
        int added = 0, replaced = 0;
        foreach (var zip in Directory.GetFiles(Path.Combine(media, "cars"), "*.zip", SearchOption.AllDirectories).OrderBy(z => z))
        {
            var data = File.ReadAllBytes(zip);
            int end = LastIndexOf(data, new byte[] { 0x50, 0x4b, 0x05, 0x06 });
            if (end < 0) { Console.WriteLine("  not a zip: " + zip); continue; }
            int entries = BitConverter.ToUInt16(data, end + 10);
            uint size = BitConverter.ToUInt32(data, end + 12);
            int start = BitConverter.ToInt32(data, end + 16);
            string rel = Path.GetRelativePath(media, zip).ToLowerInvariant().Replace('/', '\\');
            string gamePath = "game:\\media\\" + rel;
            string line = $"  <Zip version=\"1\" path=\"{gamePath}\" priority=\"80\" dirstart=\"{start}\" dirsize=\"{size}\" direntries=\"{entries}\" />";
            var pattern = new Regex(@"[ \t]*<Zip [^>]*path=""" + Regex.Escape(gamePath) + @"""[^>]*/>", RegexOptions.IgnoreCase);
            if (pattern.IsMatch(text)) { text = pattern.Replace(text, line.Replace("$", "$$"), 1); replaced++; }
            else { int close = text.LastIndexOf("</ZipFiles>", StringComparison.Ordinal); text = text.Substring(0, close) + line + "\r\n" + text.Substring(close); added++; }
        }
        File.WriteAllText(Path.Combine(media, "zipmanifest.xml"), text, new UTF8Encoding(true));
        Console.WriteLine($"manifest: {added} zips added, {replaced} replaced");
    }

    // param_guids.txt: next to the sources in a developer build, else the copy embedded in the executable.
    public static string ParamTablePath()
    {
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "param_guids.txt"), Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "param_guids.txt") })
            if (File.Exists(candidate)) return candidate;
        string temp = Path.Combine(Path.GetTempPath(), "fh3cars_param_guids.txt");
        using var resource = typeof(Pipeline).Assembly.GetManifestResourceStream("param_guids.txt") ?? throw new FileNotFoundException("param_guids.txt is neither next to the program nor embedded");
        using var file = File.Create(temp);
        resource.CopyTo(file);
        return temp;
    }

    static int LastIndexOf(byte[] data, byte[] needle)
    {
        for (int i = data.Length - needle.Length; i >= 0; i--)
        {
            int k = 0;
            while (k < needle.Length && data[i + k] == needle[k]) k++;
            if (k == needle.Length) return i;
        }
        return -1;
    }

    // media\stripped of a pack: Autoshow thumbnails and logos are FH2-format texture bundles; they get the
    // same bundle upgrade as car textures. Other files are copied.
    public static void ConvertStripped(string from, string to)
    {
        Directory.CreateDirectory(to);
        int converted = 0, copied = 0, failed = 0;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (file.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase))
            {
                try { File.WriteAllBytes(target, Program.ConvertSwatchbin(File.ReadAllBytes(file), Path.GetFileName(file))); converted++; }
                catch (Exception e) { Console.WriteLine("  " + Path.GetFileName(file) + ": " + e.Message + " (copied unchanged)"); File.Copy(file, target, true); failed++; }
            }
            else { File.Copy(file, target, true); copied++; }
        }
        Console.WriteLine($"stripped: {converted} textures converted, {copied} files copied, {failed} failed");
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
