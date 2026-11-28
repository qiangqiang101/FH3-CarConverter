// Test converter: reads a car zip (never modified) and writes an FH3 copy, using ForzaTech Studio's
// conversion services in the same order as its batch zip conversion, plus material path conversion
// (FH3 library lookup by name; files missing in FH3 are copied from the source game into converted\).
// usage: ftcar <input.zip> <output.zip> [sourceGameRoot]
using System;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Loader;
using ForzaTechStudio.Services;
using ForzaTools.Bundles;

class Program
{
    public static string Studio = Environment.GetEnvironmentVariable("FORZATECH_STUDIO") ?? @"D:\Games\FH2\ForzaTech.Studio";
    public static string DriverDonor;
    public static float DriverRaise;
    public static float DriverScale = 1f;
    public static int CarIdOverride;   // --car-id: the pack database id of the car, when it differs from the FM5 carbin ordinal
    public static float HandsLower, HandsSpread;   // HandsSpread: metres, hands moved outward along the wheel
    public static bool DriverScaleSet, DriverRaiseSet;
    public static float DriverRecline;   // degrees, positive leans the driver back
    public static bool DriverReclineSet, HandsLowerSet;   // FH3 car whose male/female driver animations are borrowed (--driver-donor)
    public static string Fh3Root = Environment.GetEnvironmentVariable("FH3_ROOT") ?? @"D:\Games\FH2\Opus_1.0.125.0_x64__8wekyb3d8bbwe\Mount";

    // FH2's Mount folder: FH2_ROOT, else the Anthem_* package next to the default FH3 install.
    public static string DefaultFh2Root()
    {
        var env = Environment.GetEnvironmentVariable("FH2_ROOT");
        if (!string.IsNullOrEmpty(env)) return env;
        try { var dirs = Directory.GetDirectories(@"D:\Games\FH2", "Anthem_*"); if (dirs.Length > 0) return Path.Combine(dirs[0], "Mount"); } catch { }
        return @"D:\Games\FH2\Anthem\Mount";
    }

    static int Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            foreach (var dir in new[] { Studio, Path.Combine(Studio, "libs") })
            {
                var p = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
            }
            return null;
        };
        if (args.Length == 0 || !args[0].StartsWith("--") && !args[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return Pipeline.Commands(args);
        if (args[0] == "--guids") { ParamGuids.Learn(args[1], args[2], int.Parse(args[3])); return 0; }
        if (args[0] == "--donors") { DonorScan.Build(Fh3Root, args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "driver_donors.txt")); return 0; }
        if (args[0] == "--mkswatch") { int w = int.Parse(args[2]), h = int.Parse(args[3]); File.WriteAllBytes(args[4], MaskBake.BuildBc7Public(w, h, File.ReadAllBytes(args[1]), true)); Console.WriteLine($"{w}x{h} BC7 swatchbin -> {args[4]}"); return 0; }
        string source = args.Length > 2 && args[2] != "-" ? args[2] : DefaultFh2Root();
        return Run(args[0], args[1], source);
    }

    // Any texture bundle outside a car zip (Autoshow thumbnails in media\stripped, manufacturer logos).
    public static byte[] ConvertSwatchbin(byte[] data, string name) => ConvertBundle(new ConversionService(), data, name, ForzaGameTarget.FH3);

    static byte[] ConvertBundle(ConversionService service, byte[] data, string name, ForzaGameTarget target)
    {
        var bundle = new Bundle();
        bundle.Load(new MemoryStream(data));
        var r = new ConversionResult();
        service.ModelCarbinConversion.ConvertModelbinBundle(bundle, target, r, new ConversionOptions { SourceModelbinFileName = name });
        using var m = new MemoryStream();
        bundle.SerializeConverted(m);
        return m.ToArray();
    }

    public static int Run(string input, string output, string sourceRoot)
    {
        if (string.IsNullOrEmpty(sourceRoot) || sourceRoot == "-") sourceRoot = DefaultFh2Root();
        var service = new ConversionService();
        var target = ForzaGameTarget.FH3;
        ParamGuids.LoadTable(Pipeline.ParamTablePath());
        string carName = Path.GetFileNameWithoutExtension(input);
        string work = Path.Combine(Path.GetTempPath(), "ftcar_work_" + carName);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        int converted = 0, copied = 0, failed = 0, pathsOk = 0, pathsFailed = 0, materialsRemapped = 0, shaderCleanup = 0, paramsUpgraded = 0, paramsDropped = 0, layoutsConverted = 0, buffersConverted = 0, skeletonsUpgraded = 0, driversAdded = 0;
        var driverDefaults = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); bool hasMale = false, hasFemale = false; byte[]? sourceSkeleton = null;
        var bundles = new List<(string name, Bundle bundle, List<string> failedPaths)>();
        using var src = ZipFile.OpenRead(input);
        if (File.Exists(output)) File.Delete(output);
        using var result = ZipFile.Open(output, ZipArchiveMode.Create);
        foreach (var entry in src.Entries)
        {
            if (entry.FullName.EndsWith("/")) continue;
            byte[] data;
            using (var s = entry.Open()) using (var m = new MemoryStream()) { s.CopyTo(m); data = m.ToArray(); }
            string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            byte[] outData = data;
            try
            {
                if (ext == ".modelbin")
                {
                    var bundle = new Bundle();
                    bundle.Load(new MemoryStream(data));
                    var r = new ConversionResult();
                    var options = new ConversionOptions { SourceModelbinFileName = entry.Name, CarZipName = carName, TargetGamePath = Fh3Root, SourceGamePath = sourceRoot, EnablePathConversion = true,
                                                          EnableAdvancedVlayBlobPatch = true, RemoveConflictingShaderParameters = true, SourceDetectedGame = "FM5 / FH2" };
                    service.ModelbinConversion.ConvertModelbinBundle(bundle, target, r, options);
                    var vlayLog = new List<string>();
                    var (extraLayouts, extraBuffers) = VlayAll.Convert(service.ModelbinConversion, bundle, target, r, entry.Name, vlayLog);
                    layoutsConverted += extraLayouts; buffersConverted += extraBuffers;
                    var snapshot = service.ModelbinConversion.CaptureMaterialPathSnapshot(bundle);
                    var pr = service.PathConversion.ConvertMaterialPaths(bundle, target, Fh3Root, sourceRoot, r);
                    pathsOk += pr.SuccessfulPaths;
                    pathsFailed += pr.FailedPaths;
                    var failedList = pr.FailedPathList == null ? new List<string>() : pr.FailedPathList.Cast<object>().Select(o => o.ToString()!).ToList();
                    if (failedList.Count > 0)
                    {
                        var log = new List<string>();
                        service.PathConversion.HandleUnsuccessfulPaths(bundle, target, Fh3Root, sourceRoot, failedList, work, carName, log);
                        foreach (var l in log.Where(l => l.Contains("not found"))) Console.WriteLine("  " + entry.FullName + ": " + l.Trim());
                    }
                    var mapLog = new List<string>();
                    var (remapped, unresolved) = MaterialMap.Apply(bundle, service.PathConversion, Fh3Root, mapLog);
                    // Small flat colour tiles (red/white panels of the DW12 liveries, red details of the E21) are real
                    // decals now that textured livery slots render correctly.
                    Func<string, byte[]?> textureBytes = texturePath =>
                    {
                        // "Game:\media\cars\<car>\<rel>" -> work\converted\<file> or the source zip entry <rel>.
                        int at = texturePath.IndexOf(carName + "\\", StringComparison.OrdinalIgnoreCase);
                        if (at < 0) return null;
                        string rel = texturePath.Substring(at + carName.Length + 1);
                        if (rel.StartsWith("converted\\", StringComparison.OrdinalIgnoreCase))
                        {
                            string f = Path.Combine(work, "converted", rel.Substring("converted\\".Length));
                            return File.Exists(f) ? File.ReadAllBytes(f) : null;
                        }
                        string wanted = rel.Replace('\\', '/');
                        foreach (var z in src.Entries)
                            if (string.Equals(z.FullName.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase))
                            { using var zs = z.Open(); using var zm = new MemoryStream(); zs.CopyTo(zm); return zm.ToArray(); }
                        return null;
                    };
                    // Mask-only decals (opacity texture tinted by the slot colour) become real colour+alpha textures.
                    MaskBake.Apply(bundle, textureBytes, Path.Combine(work, "converted"), carName, mapLog);
                    var (upgraded, dropped) = ParamGuids.Upgrade(bundle);
                    paramsUpgraded += upgraded; paramsDropped += dropped;
                    LiveryParams.Apply(bundle, mapLog);
                    // Full-colour decals take FH3's default gloss map in the second texture slot (as FH3's own
                    // full-colour badges do); the decal's alpha comes from the colour texture itself.
                    MirrorParams.Apply(bundle, Fh3Root, mapLog);
                    BackfaceGeo.Apply(bundle, mapLog, entry.FullName);
                    LightBulbs.Apply(bundle, entry.FullName, Fh3Root, mapLog);
                    LiveryOpacity.Apply(bundle, diffusePath => @"Game:\Media\_library\textures\swatches\defaultshader_glos_3f5b86bd-eed7-4cbb-90f1-4d83df5e78ef.swatchbin", mapLog);
                    LiveryNative.Apply(bundle, Fh3Root, mapLog);
                    service.ModelbinConversion.ApplyAdvancedVlayBlobPatch(bundle, target, r, options);
                    { var original = new Bundle(); original.Load(new MemoryStream(data)); WheelAxisRotate.Apply(original, bundle, mapLog); TangentFix.Apply(original, bundle, mapLog); PositionPack.Apply(original, bundle, mapLog); GlassLayout.Apply(bundle, Fh3Root, mapLog); }
                    skeletonsUpgraded += SkeletonFix.Upgrade(bundle);
                    foreach (var w in r.Warnings) Console.WriteLine("  warn " + entry.FullName + ": " + w);
                    // No RemoveConflictingShaderParameters: it treats every path-converted material as a swap and
                    // clears the livery texture parameters.
                    _ = snapshot;
                    foreach (var l in mapLog) Console.WriteLine("  " + entry.FullName + ": " + l.Trim());
                    materialsRemapped += remapped;
                    using var m = new MemoryStream();
                    bundle.SerializeConverted(m);
                    outData = m.ToArray();
                    converted++;
                }
                else if (ext == ".carbin")
                {
                    string tin = Path.Combine(Path.GetTempPath(), "ftcar_in.carbin"), tout = Path.Combine(Path.GetTempPath(), "ftcar_out.carbin");
                    File.WriteAllBytes(tin, data);
                    var r = service.ModelCarbinConversion.ConvertCarbin(tin, tout, target, new ConversionOptions());
                    foreach (var e in r.Errors) Console.WriteLine("  carbin error: " + e);
                    if (r.Success)
                    {
                        // Decal slots: FH3's own livery cars keep paint-zone mask 2 on textured carpaint_livery slots,
                        // but for FM5/FH2 decal panels that zone treatment hides the decal texture (the panel draws
                        // as plain paint). With the mask bit cleared the panels draw their decals over the paint.
                        var (lm, le) = CarbinFix.LiveryToPlain(tout);
                        Console.WriteLine($"  carbin: livery material entries made plain in {lm} model(s), {le} entries");
                        if (CarIdOverride > 0)
                        {
                            int moved = CarbinFix.RemapCarId(tout, CarIdOverride);
                            if (moved > 0) Console.WriteLine($"  carbin: car id moved to {CarIdOverride} ({moved} id(s))");
                        }
                        outData = File.ReadAllBytes(tout); converted++;
                    }
                    else { Console.WriteLine("  carbin conversion failed; original kept"); failed++; }
                }
                else if (entry.Name.Equals("ManufacturerColors.bin", StringComparison.OrdinalIgnoreCase))
                {
                    var log = new List<string>();
                    MfcConvert.ZipHas = n => src.Entries.Any(e => e.FullName.EndsWith("/" + n, StringComparison.OrdinalIgnoreCase) || e.FullName.Equals(n, StringComparison.OrdinalIgnoreCase));
                    outData = MfcConvert.Convert(data, log);
                    foreach (var l in log) Console.WriteLine("  " + entry.FullName + ": " + l.Trim());
                    converted++;
                }
                else if (entry.Name.Equals("lights.bin", StringComparison.OrdinalIgnoreCase))
                {
                    using var i = new MemoryStream(data);
                    using var o = new MemoryStream();
                    service.LightsBinConversion.Convert(i, o, target);
                    outData = o.ToArray();
                    converted++;
                }
                else if (ext == ".materialbin")
                {
                    // Car-local materials (materials\... inside the zip): same bundle upgrade as library copies.
                    outData = ConvertBundle(service, data, entry.Name, target);
                    converted++;
                }
                else if (ext == ".swatchbin")
                {
                    // FH3 (Xbox package) keeps Durango-tiled textures: only the bundle format changes (v1.1).
                    outData = ConvertBundle(service, data, entry.Name, target);
                    converted++;
                }
                else copied++;
            }
            catch (Exception e)
            {
                Console.WriteLine("  ERROR " + entry.FullName + ": " + e.GetType().Name + ": " + e.Message);
                if (failed == 0) Console.WriteLine((e.InnerException ?? e).ToString());
                outData = data;
                failed++;
            }
            var outEntry = result.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            using (var s = outEntry.Open()) s.Write(outData, 0, outData.Length);
            if (entry.FullName.StartsWith("scene/Drivers/default/", StringComparison.OrdinalIgnoreCase)) driverDefaults[entry.FullName.Substring("scene/Drivers/default/".Length)] = outData;
            if (entry.FullName.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase)) sourceSkeleton = data;
            if (entry.FullName.StartsWith("scene/Drivers/male/", StringComparison.OrdinalIgnoreCase)) hasMale = true;
            if (entry.FullName.StartsWith("scene/Drivers/female/", StringComparison.OrdinalIgnoreCase)) hasFemale = true;
        }
        // FH3 plays the driver animations of the player's avatar rig ("male"/"female" folders); FM5/FH2 cars only
        // ship the old "default" rig, which FH3 cannot retarget. A donor FH3 car's male/female sets are used, with
        // the Hips moved to this car's seat (source default Hips + the donor's own male/female-to-default offset).
        if ((!hasMale || !hasFemale) && driverDefaults.TryGetValue("idle.gr2", out var sourceIdle))
        {
            string tmp = Path.Combine(work, "drivers"); Directory.CreateDirectory(tmp);
            string sourceIdlePath = Path.Combine(tmp, "source_idle.gr2"); File.WriteAllBytes(sourceIdlePath, sourceIdle);
            var sourceHips = GrannyRetarget.HipsPosition(sourceIdlePath);
            if (sourceHips == null) Console.WriteLine("  drivers: source idle has no constant Hips position; male/female sets not added");
            else
            {
                float[]? sourceSpindleEarly = sourceSkeleton == null ? null : SkeletonBones.Position(sourceSkeleton, "boneSteeringWheelSpindle");
                DonorScan.Entry? tableDonor = null;
                if (DriverDonor == null && sourceSpindleEarly != null)
                {
                    tableDonor = DonorScan.Best(new System.Numerics.Vector3(sourceHips[0], sourceHips[1], sourceHips[2]), new System.Numerics.Vector3(sourceSpindleEarly[0], sourceSpindleEarly[1], sourceSpindleEarly[2]), out float fit);
                    if (tableDonor != null) Console.WriteLine($"  drivers: closest seat geometry among FH3 cars: {tableDonor.Car} (mismatch {fit:0.###} m)");
                }
                // Centred seats (formula cars) use the BAC Mono's pose, which was tuned in game together with the
                // scale/raise/recline/hands defaults below; other cars take the closest FH3 seat geometry.
                string donorName = DriverDonor ?? (Math.Abs(sourceHips[0]) < 0.15f ? "BAC_Mono_14" : tableDonor?.Car ?? (sourceHips[0] < 0 ? "FOR_Mustang_15" : "ARI_Atom_13"));
                string donorZip = Path.Combine(Fh3Root, "media", "cars", donorName + ".zip");
                if (!File.Exists(donorZip)) { donorName = "BAC_Mono_14"; donorZip = Path.Combine(Fh3Root, "media", "cars", donorName + ".zip"); }
                using var donor = ZipFile.OpenRead(donorZip);
                // Preferred placement: keep the donor's hands on this car's steering wheel, i.e. move the whole
                // driver by the difference of the two cars' steering wheel pivots (boneSteeringWheelSpindle).
                float[]? sourceSpindle = sourceSkeleton == null ? null : SkeletonBones.Position(sourceSkeleton, "boneSteeringWheelSpindle");
                float[]? donorSpindle = null;
                var donorSkeleton = donor.GetEntry("scene/" + donorName + "_skeleton.modelbin");
                if (donorSkeleton != null) { using var ds = donorSkeleton.Open(); using var dm = new MemoryStream(); ds.CopyTo(dm); donorSpindle = SkeletonBones.Position(dm.ToArray(), "boneSteeringWheelSpindle"); }
                float[]? donorDefaultHips = null;
                var donorDefault = donor.GetEntry("scene/Drivers/default/idle.gr2");
                if (donorDefault != null) { string dp = Path.Combine(tmp, "donor_default_idle.gr2"); donorDefault.ExtractToFile(dp, true); donorDefaultHips = GrannyRetarget.HipsPosition(dp); }
                foreach (var gender in new[] { "male", "female" })
                {
                    if (gender == "male" ? hasMale : hasFemale) continue;
                    var genderIdle = donor.GetEntry("scene/Drivers/" + gender + "/idle.gr2");
                    if (genderIdle == null || donorDefaultHips == null) continue;
                    string gp = Path.Combine(tmp, "donor_" + gender + "_idle.gr2"); genderIdle.ExtractToFile(gp, true);
                    var genderHips = GrannyRetarget.HipsPosition(gp);
                    if (genderHips == null) continue;
                    float[] hipsTarget = new float[3];
                    bool byWheel = sourceSpindle != null && donorSpindle != null;
                    // The borrowed files also pose the car's steering wheel (tracks root_boneSteeringWheel at the
                    // standard anchor and boneSteeringWheel below it): give them this car's wheel pivot and tilt.
                    float[]? wheelLocal = null, wheelOrient = null;
                    if (sourceSpindle != null && sourceSkeleton != null)
                    {
                        var m = SkeletonMatrices.Matrix(sourceSkeleton, "boneSteeringWheelSpindle")!.Value;
                        if (Environment.GetEnvironmentVariable("FTCAR_WHEELAXIS") == "rot" && SkeletonMatrices.NeedsAxisFix(m)) { m = SkeletonMatrices.Canonical(m); Console.WriteLine("  drivers: spindle axes differ from FH3's convention; wheel pose written with the canonical orientation"); }
                        wheelLocal = new[] { sourceSpindle[0] - 0f, sourceSpindle[1] - 1.8681f, sourceSpindle[2] - 0.33f };
                        // Granny stores the bone rotation whose standard matrix is the transpose of the modelbin's
                        // row-vector matrix; System.Numerics' row-vector CreateFromRotationMatrix delivers exactly that.
                        var rows = m; rows.M14 = rows.M24 = rows.M34 = 0; rows.M41 = rows.M42 = rows.M43 = 0; rows.M44 = 1;
                        var q = System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(rows));
                        wheelOrient = new[] { q.X, q.Y, q.Z, q.W };
                    }
                    for (int i = 0; i < 3; i++) hipsTarget[i] = byWheel ? genderHips[i] + (sourceSpindle![i] - donorSpindle![i]) : sourceHips[i] + (genderHips[i] - donorDefaultHips[i]);
                    // Without the donor table, FH3 drivers grip a road wheel at "10 and 2", about 9 cm above the
                    // pivot, while a formula wheel is gripped at pivot height.
                    // Formula cars (centred seat, open wheels) get a slightly smaller driver by default: their tubs
                    // are too shallow for the full-height avatar (feet through the floor). Explicit options win.
                    if (!DriverScaleSet && Math.Abs(sourceHips[0]) < 0.15f) DriverScale = 0.9f;
                    if (!DriverRaiseSet && Math.Abs(sourceHips[0]) < 0.15f) DriverRaise = 0.03f;   // tuned in game
                    hipsTarget[1] += DriverRaise;   // --driver-raise: per-car height tweak (metres, may be negative)
                    // A scaled body reaches less far: move the hips toward the wheel by the lost fraction.
                    if (DriverScale != 1f && sourceSpindle != null)
                        for (int i = 0; i < 3; i++) hipsTarget[i] += (1f - DriverScale) * (sourceSpindle[i] - hipsTarget[i]);
                    // Recline: rotate the body about the car's x axis (lean back) around the hips, then move the
                    // hips so the hands (near the wheel pivot) stay where they were.
                    if (!DriverReclineSet && Math.Abs(sourceHips[0]) < 0.15f) DriverRecline = 20f;   // tuned in game
                    if (!HandsLowerSet && Math.Abs(sourceHips[0]) < 0.15f) HandsLower = 0.045f;      // tuned in game
                    float[]? hipsOrient = null;
                    if (DriverRecline != 0f && sourceSpindle != null)
                    {
                        var donorOrient = GrannyRetarget.HipsOrientation(gp);
                        if (donorOrient != null)
                        {
                            var lean = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, -DriverRecline * MathF.PI / 180f);
                            var q = System.Numerics.Quaternion.Normalize(lean * new System.Numerics.Quaternion(donorOrient[0], donorOrient[1], donorOrient[2], donorOrient[3]));
                            hipsOrient = new[] { q.X, q.Y, q.Z, q.W };
                            var wheel = new System.Numerics.Vector3(sourceSpindle[0], sourceSpindle[1], sourceSpindle[2]);
                            var h = new System.Numerics.Vector3(hipsTarget[0], hipsTarget[1], hipsTarget[2]);
                            var moved = wheel - System.Numerics.Vector3.Transform(wheel - h, lean);
                            hipsTarget = new[] { moved.X, moved.Y, moved.Z };
                            Console.WriteLine($"  drivers: {gender} reclined {DriverRecline:0.#} deg, hips moved to ({moved.X:0.###}, {moved.Y:0.###}, {moved.Z:0.###})");
                        }
                    }
                    Console.WriteLine($"  drivers: {gender} set from {donorName}, placed by {(byWheel ? "steering wheel pivot" : "seat")}, Hips at ({hipsTarget[0]:0.###}, {hipsTarget[1]:0.###}, {hipsTarget[2]:0.###})");
                    var log = new List<string>();
                    GrannyRetarget.ArmDrop = null;
                    if (HandsLower != 0f || HandsSpread != 0f)
                    {
                        // Upper-arm bones pitch about world X by asin(drop / arm length ~0.55 m); their parents'
                        // world orientation comes from the FH3 male rig in the donor's idle pose.
                        string rigZip = Path.Combine(Fh3Root, "media", "drivers", gender + ".zip");
                        string rigPath = Path.Combine(tmp, gender + "_driver.gr2");
                        using (var rz = ZipFile.OpenRead(rigZip)) rz.GetEntry("driver.gr2")!.ExtractToFile(rigPath, true);
                        var list = new List<(System.Numerics.Quaternion, string)>();
                        foreach (var (parentBone, armBone) in new[] { ("LeftShoulder", "LeftArm"), ("RightShoulder", "RightArm") })
                        {
                            var pw = BodyMeasure.WorldOrientation(rigPath, gp, parentBone);
                            if (pw != null) list.Add((pw.Value, armBone));
                        }
                        GrannyRetarget.ArmDrop = list.ToArray();
                        GrannyRetarget.ArmDropAngle = MathF.Asin(Math.Clamp(HandsLower / 0.55f, -1f, 1f));
                        GrannyRetarget.ArmSpreadAngle = MathF.Asin(Math.Clamp(HandsSpread / 0.5f, -1f, 1f));
                        Console.WriteLine($"  drivers: {gender} hands lowered {HandsLower * 100:0.#} cm ({GrannyRetarget.ArmDropAngle * 180 / MathF.PI:0.#} deg at the shoulders)");
                    }
                    foreach (var de in donor.Entries)
                    {
                        if (!de.FullName.StartsWith("scene/Drivers/" + gender + "/", StringComparison.OrdinalIgnoreCase) || de.FullName.EndsWith("/")) continue;
                        string inPath = Path.Combine(tmp, "in_" + de.Name), outPath = Path.Combine(tmp, "out_" + de.Name);
                        de.ExtractToFile(inPath, true);
                        GrannyRetarget.Retarget(inPath, outPath, hipsTarget, log, wheelLocal, wheelOrient, DriverScale, hipsOrient);
                        byte[] bytes = File.ReadAllBytes(outPath);
                        var e = result.CreateEntry(de.FullName, CompressionLevel.Optimal);
                        using var s = e.Open(); s.Write(bytes, 0, bytes.Length);
                        driversAdded++;
                    }
                    foreach (var l in log) Console.WriteLine("  " + l.Trim());
                }
            }
        }
        // Files copied from the source game for materials FH3 lacks, converted to PC textures where needed.
        int extra = 0, textures = 0;
        string convertedDir = Path.Combine(work, "converted");
        if (Directory.Exists(convertedDir))
        {
            // The copied materials' own textures (FH2 tiling/mask maps FH3 lacks). The material files are
            // bundle-converted below; the texture copies are converted like other swatchbins.
            var log = new List<string>();
            foreach (var file in Directory.GetFiles(convertedDir, "*.materialbin"))
                textures += MaterialTextures.Fix(file, Fh3Root, sourceRoot, carName.ToLowerInvariant(), convertedDir, log);
            foreach (var l in log) Console.WriteLine(l);
        }
        if (Directory.Exists(convertedDir))
            foreach (var file in Directory.GetFiles(convertedDir, "*", SearchOption.AllDirectories))
            {
                byte[] data = File.ReadAllBytes(file);
                if (file.EndsWith(".materialbin", StringComparison.OrdinalIgnoreCase))
                {
                    // FH2 material: same bundle conversion as models (v1.1, FH3 blob layouts).
                    var bundle = new Bundle();
                    bundle.Load(new MemoryStream(data));
                    var r = new ConversionResult();
                    service.ModelCarbinConversion.ConvertModelbinBundle(bundle, target, r, new ConversionOptions { SourceModelbinFileName = Path.GetFileName(file) });
                    using var m = new MemoryStream();
                    bundle.SerializeConverted(m);
                    data = m.ToArray();
                }
                if (file.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase))
                    data = ConvertBundle(service, data, Path.GetFileName(file), target);
                string rel = "converted/" + Path.GetRelativePath(convertedDir, file).Replace('\\', '/');
                var e = result.CreateEntry(rel, CompressionLevel.Optimal);
                using (var s = e.Open()) s.Write(data, 0, data.Length);
                extra++;
            }
        Console.WriteLine($"converted {converted}, copied {copied}, failed {failed}; material paths ok {pathsOk}, needing copies {pathsFailed}; materials remapped to FH3 {materialsRemapped}; parameters upgraded to v3 {paramsUpgraded}, dropped {paramsDropped}; skeletons set to v1 {skeletonsUpgraded}; driver animation files added {driversAdded}; extra vertex layouts converted {layoutsConverted} ({buffersConverted} buffers); files copied from source {extra} (textures for copied materials: {textures})");
        LightFiles.Add(result, src, carName);
        return failed == 0 ? 0 : 2;
    }
}
