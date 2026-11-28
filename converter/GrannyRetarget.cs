// Driver animation retarget for FH3: FM5/FH2 cars ship only the old "default" driver rig animations, FH3
// plays its "male"/"female" rig animations, which are a different skeleton. A donor FH3 car's male/female
// files are reused with the Hips track moved to the converted car's seat position (in FH3's male/female
// files Hips and Cog positions are constants, so moving one 3-float control per file is enough).
// Files are read, patched in memory and written back through granny2_x64.dll.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

static class GrannyRetarget
{
    const string Dll = "granny2_x64.dll";  // loaded from the ForzaTech Studio folder by GrannyLoader
    static readonly string DllPath = GrannyLoader.Path;
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr GrannyReadEntireFile([MarshalAs(UnmanagedType.LPStr)] string fileName);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr GrannyGetFileInfo(IntPtr file);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void GrannyFreeFile(IntPtr file);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern uint GrannyGetFileTypeTag(IntPtr file);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr GrannyBeginFileDataTreeWriting(IntPtr rootType, IntPtr rootObject, int defaultTypeSection, int defaultObjectSection);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern bool GrannyWriteDataTreeToFile(IntPtr writer, uint fileTypeTag, IntPtr platformMagic, [MarshalAs(UnmanagedType.LPStr)] string fileName, int fileSectionCount);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void GrannyEndFileDataTreeWriting(IntPtr writer);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr LoadLibraryA(string name);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

    static IntPtr module, fileInfoType, thisPlatform;

    static void Init()
    {
        if (module != IntPtr.Zero) return;
        module = LoadLibraryA(DllPath);
        fileInfoType = Marshal.ReadIntPtr(GetProcAddress(module, "GrannyFileInfoType"));
        thisPlatform = Marshal.ReadIntPtr(GetProcAddress(module, "GrannyGRNFileMV_ThisPlatform"));
    }

    // Reads the constant Hips position of an animation file (null when Hips is not a constant curve).
    public static float[]? HipsPosition(string file)
    {
        Init();
        IntPtr f = GrannyReadEntireFile(file);
        if (f == IntPtr.Zero) return null;
        try
        {
            IntPtr controls = FindHipsPositionControls(GrannyGetFileInfo(f), out _);
            if (controls == IntPtr.Zero) return null;
            var r = new float[3];
            Marshal.Copy(controls, r, 0, 3);
            return r;
        }
        finally { GrannyFreeFile(f); }
    }

    // Copies `donor` to `output` with the Hips position set to `hips`. Returns false when the file has no
    // constant Hips position track (then the donor is copied unchanged).
    // Replaces the Hips track's scale/shear curve by a constant uniform scale (a new DaConstant32f curve
    // object: header Format=3 Degree=0, Padding, Controls[9] = 3x3 matrix) so the whole body shrinks.
    static bool ScaleHips(IntPtr info, float scale)
    {
        if (!Member(fileInfoType, "TrackGroups", out int tgOffset, out IntPtr tgDef)) return false;
        int groups = Marshal.ReadInt32(info + tgOffset);
        IntPtr groupRefs = Marshal.ReadIntPtr(info + tgOffset + 4);
        IntPtr groupType = DefRef(tgDef);
        IntPtr curveType = Marshal.ReadIntPtr(GetProcAddress(module, "GrannyCurveDataDaConstant32fType"));
        if (curveType == IntPtr.Zero) return false;
        for (int g = 0; g < groups; g++)
        {
            IntPtr group = Marshal.ReadIntPtr(groupRefs + g * 8);
            if (!Member(groupType, "TransformTracks", out int ttOffset, out IntPtr ttDef)) continue;
            int tracks = Marshal.ReadInt32(group + ttOffset);
            IntPtr trackArray = Marshal.ReadIntPtr(group + ttOffset + 4);
            IntPtr trackType = DefRef(ttDef);
            int trackSize = TypeSize(trackType);
            Member(trackType, "Name", out int nameOffset, out _);
            Member(trackType, "ScaleShearCurve", out int curveOffset, out IntPtr curveDef);
            for (int i = 0; i < tracks; i++)
            {
                IntPtr track = trackArray + i * trackSize;
                IntPtr namePtr = Marshal.ReadIntPtr(track + nameOffset);
                if (namePtr == IntPtr.Zero || Marshal.PtrToStringAnsi(namePtr) != "Hips") continue;
                IntPtr curve = track + curveOffset;
                Member(DefRef(curveDef), "CurveData", out int dataOffset, out _);
                // New curve object: int16 Format, int16 Degree, int16 Padding (+pad), int32 count, ptr controls.
                IntPtr obj = Marshal.AllocHGlobal(32);
                for (int k = 0; k < 32; k++) Marshal.WriteByte(obj + k, 0);
                Marshal.WriteInt16(obj, 3); Marshal.WriteInt16(obj + 2, 0); Marshal.WriteInt16(obj + 4, 0);
                Member(curveType, "Controls", out int controlsOffset, out _);
                IntPtr controls = Marshal.AllocHGlobal(9 * 4);
                float[] m = { scale, 0, 0, 0, scale, 0, 0, 0, scale };
                Marshal.Copy(m, 0, controls, 9);
                Marshal.WriteInt32(obj + controlsOffset, 9);
                Marshal.WriteIntPtr(obj + controlsOffset + 4, controls);
                Marshal.WriteIntPtr(curve + dataOffset, curveType);
                Marshal.WriteIntPtr(curve + dataOffset + 8, obj);
                return true;
            }
        }
        return false;
    }

    // Reads the Hips track's constant orientation (x y z w) or null.
    public static float[]? HipsOrientation(string file)
    {
        Init();
        IntPtr f = GrannyReadEntireFile(file);
        if (f == IntPtr.Zero) return null;
        try
        {
            IntPtr c = FindTrackControls(GrannyGetFileInfo(f), "Hips", "OrientationCurve", "D4Constant32f");
            if (c == IntPtr.Zero) return null;
            var r = new float[4]; Marshal.Copy(c, r, 0, 4); return r;
        }
        finally { GrannyFreeFile(f); }
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int GrannyCurveGetKnotCount(IntPtr curve);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int GrannyCurveGetDimension(IntPtr curve);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void GrannyCurveExtractKnotValues(IntPtr curve, int knotIndex, int knotCount, float[] knots, float[] controls, float[] identity);

    // Rotates a track's orientation curve, constant or animated, by a world rotation:
    // q' = inv(Pw) * R * Pw * q for every knot (Pw = parent world orientation). Animated curves are rewritten
    // as uncompressed DaK32fC32f curves.
    static bool RotateTrack(IntPtr info, string track, Quaternion parentWorld, Quaternion worldRotation)
    {
        IntPtr curve = FindTrackCurve(info, track, "OrientationCurve");
        if (curve == IntPtr.Zero) return false;
        var pre = Quaternion.Inverse(parentWorld) * worldRotation * parentWorld;
        IntPtr c = FindTrackControls(info, track, "OrientationCurve", "D4Constant32f");
        if (c != IntPtr.Zero)
        {
            var v = new float[4]; Marshal.Copy(c, v, 0, 4);
            var r = Quaternion.Normalize(pre * new Quaternion(v[0], v[1], v[2], v[3]));
            Marshal.Copy(new[] { r.X, r.Y, r.Z, r.W }, 0, c, 4);
            return true;
        }
        int dim = GrannyCurveGetDimension(curve);
        if (dim != 4) return false;
        int knots = GrannyCurveGetKnotCount(curve);
        if (knots <= 0) return false;
        var k = new float[knots]; var ctl = new float[knots * 4];
        GrannyCurveExtractKnotValues(curve, 0, knots, k, ctl, new float[] { 0, 0, 0, 1 });
        for (int i = 0; i < knots; i++)
        {
            var r = Quaternion.Normalize(pre * new Quaternion(ctl[i * 4], ctl[i * 4 + 1], ctl[i * 4 + 2], ctl[i * 4 + 3]));
            ctl[i * 4] = r.X; ctl[i * 4 + 1] = r.Y; ctl[i * 4 + 2] = r.Z; ctl[i * 4 + 3] = r.W;
        }
        // New DaK32fC32f object: header {int16 Format=?, int16 Degree}, Padding, Knots[], Controls[].
        IntPtr type = Marshal.ReadIntPtr(GetProcAddress(module, "GrannyCurveDataDaK32fC32fType"));
        if (type == IntPtr.Zero) return false;
        int size = TypeSize(type);
        IntPtr obj = Marshal.AllocHGlobal(size + 16);
        for (int i = 0; i < size + 16; i++) Marshal.WriteByte(obj + i, 0);
        // Header member (inline struct {Format, Degree}) and Padding, located by name.
        int hdr = 0; IntPtr hdrDef = IntPtr.Zero;
        for (IntPtr d = type; DefType(d) != 0; d += DefSize) if (DefName(d).StartsWith("CurveDataHeader")) { Member(type, DefName(d), out hdr, out hdrDef); break; }
        int fOff = 0, dOff = 2;
        if (hdrDef != IntPtr.Zero) { Member(DefRef(hdrDef), "Format", out fOff, out _); Member(DefRef(hdrDef), "Degree", out dOff, out _); }
        Marshal.WriteInt16(obj + hdr + fOff, 1);   // Format 1 = DaK32fC32f
        Marshal.WriteInt16(obj + hdr + dOff, 1);   // Degree 1 (linear between samples)
        if (Member(type, "Padding", out int pOff, out _)) Marshal.WriteInt32(obj + pOff, 0);
        Member(type, "Knots", out int kOff, out _); Member(type, "Controls", out int cOff, out _);
        IntPtr kBuf = Marshal.AllocHGlobal(knots * 4); Marshal.Copy(k, 0, kBuf, knots);
        IntPtr cBuf = Marshal.AllocHGlobal(knots * 16); Marshal.Copy(ctl, 0, cBuf, knots * 4);
        Marshal.WriteInt32(obj + kOff, knots); Marshal.WriteIntPtr(obj + kOff + 4, kBuf);
        Marshal.WriteInt32(obj + cOff, knots * 4); Marshal.WriteIntPtr(obj + cOff + 4, cBuf);
        Marshal.WriteIntPtr(curve, type);
        Marshal.WriteIntPtr(curve + 8, obj);
        return true;
    }

    // Address of a track's curve2 struct (the variant {type, object}).
    static IntPtr FindTrackCurve(IntPtr info, string trackName, string curveName)
    {
        if (!Member(fileInfoType, "TrackGroups", out int tgOffset, out IntPtr tgDef)) return IntPtr.Zero;
        int groups = Marshal.ReadInt32(info + tgOffset);
        IntPtr groupRefs = Marshal.ReadIntPtr(info + tgOffset + 4);
        IntPtr groupType = DefRef(tgDef);
        for (int g = 0; g < groups; g++)
        {
            IntPtr group = Marshal.ReadIntPtr(groupRefs + g * 8);
            if (!Member(groupType, "TransformTracks", out int ttOffset, out IntPtr ttDef)) continue;
            int tracks = Marshal.ReadInt32(group + ttOffset);
            IntPtr trackArray = Marshal.ReadIntPtr(group + ttOffset + 4);
            IntPtr trackType = DefRef(ttDef);
            int trackSize = TypeSize(trackType);
            Member(trackType, "Name", out int nameOffset, out _);
            Member(trackType, curveName, out int curveOffset, out IntPtr curveDef);
            for (int i = 0; i < tracks; i++)
            {
                IntPtr track = trackArray + i * trackSize;
                IntPtr namePtr = Marshal.ReadIntPtr(track + nameOffset);
                if (namePtr == IntPtr.Zero || Marshal.PtrToStringAnsi(namePtr) != trackName) continue;
                Member(DefRef(curveDef), "CurveData", out int dataOffset, out _);
                return track + curveOffset + dataOffset;
            }
        }
        return IntPtr.Zero;
    }

    public static (Quaternion parent, string track)[]? ArmDrop;   // set by the converter: arm tracks to pitch down
    public static float ArmSpreadAngle;                            // radians about world Y, positive = hands outward
    public static float ArmDropAngle;                              // radians, positive = hands down

    public static bool Retarget(string donor, string output, float[] hips, List<string> log, float[]? wheelLocal = null, float[]? wheelOrient = null, float scale = 1f, float[]? hipsOrient = null)
    {
        Init();
        IntPtr f = GrannyReadEntireFile(donor);
        if (f == IntPtr.Zero) { log.Add("    cannot read " + donor); File.Copy(donor, output, true); return false; }
        try
        {
            IntPtr info = GrannyGetFileInfo(f);
            IntPtr controls = FindHipsPositionControls(info, out string format);
            if (controls == IntPtr.Zero)
            {
                log.Add("    " + Path.GetFileName(donor) + ": Hips position is " + format + ", copied unchanged");
                File.Copy(donor, output, true);
                return false;
            }
            Marshal.Copy(hips, 0, controls, 3);
            if (hipsOrient != null)
            {
                IntPtr o = FindTrackControls(info, "Hips", "OrientationCurve", "D4Constant32f");
                if (o != IntPtr.Zero) Marshal.Copy(hipsOrient, 0, o, 4);
                else log.Add("    " + Path.GetFileName(donor) + ": hips orientation is animated, recline not applied");
            }
            if (ArmDrop != null && (ArmDropAngle != 0f || ArmSpreadAngle != 0f))
            {
                var drop = Quaternion.CreateFromAxisAngle(Vector3.UnitX, ArmDropAngle);   // sign checked in game
                int done = 0;
                foreach (var (parent, track) in ArmDrop)
                {
                    float side = track.StartsWith("Left") ? -1f : 1f;   // sign checked in game
                    var r = Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * ArmSpreadAngle) * drop;
                    if (RotateTrack(info, track, parent, r)) done++;
                }
                log.Add("    " + Path.GetFileName(donor) + ": arms pitched down on " + done + " of " + ArmDrop.Length + " tracks");
            }
            if (scale != 1f) log.Add("    " + Path.GetFileName(donor) + ": body scale " + (ScaleHips(info, scale) ? scale.ToString("0.##") : "could not be set"));
            if (wheelLocal != null)
            {
                IntPtr wheelPos = FindTrackControls(info, "boneSteeringWheel", "PositionCurve", "D3Constant32f");
                if (wheelPos != IntPtr.Zero) Marshal.Copy(wheelLocal, 0, wheelPos, 3);
                IntPtr wheelRot = wheelOrient == null ? IntPtr.Zero : FindTrackControls(info, "boneSteeringWheel", "OrientationCurve", "D4Constant32f");
                if (wheelRot != IntPtr.Zero) Marshal.Copy(wheelOrient!, 0, wheelRot, 4);
                IntPtr anchor = FindTrackControls(info, "root_boneSteeringWheel", "PositionCurve", "D3Constant32f");
                if (anchor != IntPtr.Zero) Marshal.Copy(new[] { 0f, 1.8681f, 0.33f }, 0, anchor, 3);
                log.Add("    " + Path.GetFileName(donor) + ": wheel position " + (wheelPos != IntPtr.Zero ? "set" : "not a constant track") + ", tilt " + (wheelRot != IntPtr.Zero ? "set" : "not a constant track"));
            }
            IntPtr writer = GrannyBeginFileDataTreeWriting(fileInfoType, info, 0, 0);
            bool ok = GrannyWriteDataTreeToFile(writer, GrannyGetFileTypeTag(f), thisPlatform, output, 1);
            GrannyEndFileDataTreeWriting(writer);
            if (!ok) { log.Add("    write failed for " + output); File.Copy(donor, output, true); }
            return ok;
        }
        finally { GrannyFreeFile(f); }
    }

    // --- data tree navigation (same layout rules as GrannyDump) ---
    const int DefSize = 44;
    static int DefType(IntPtr d) => Marshal.ReadInt32(d);
    static string DefName(IntPtr d) { IntPtr p = Marshal.ReadIntPtr(d + 4); return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p)!; }
    static IntPtr DefRef(IntPtr d) => Marshal.ReadIntPtr(d + 12);
    static int DefWidth(IntPtr d) => Marshal.ReadInt32(d + 20);

    static int MemberSize(IntPtr d)
    {
        int w = Math.Max(1, DefWidth(d));
        switch (DefType(d))
        {
            case 1: return TypeSize(DefRef(d));
            case 2: return 8; case 3: return 12; case 4: return 12; case 5: return 16; case 7: return 20; case 8: return 8; case 9: return 68;
            case 10: return 4 * w; case 11: case 12: case 13: case 14: return w;
            case 15: case 16: case 17: case 18: case 21: return 2 * w;
            case 19: case 20: return 4 * w; case 22: return 8;
            default: return 0;
        }
    }
    static int MemberAlign(IntPtr d)
    {
        switch (DefType(d))
        {
            case 1: return TypeAlign(DefRef(d));
            case 2: case 3: case 4: case 5: case 7: case 8: case 22: case 9: case 10: case 19: case 20: return 4;
            case 15: case 16: case 17: case 18: case 21: return 2;
            default: return 1;
        }
    }
    static int TypeAlign(IntPtr t) { int a = 1; for (IntPtr d = t; DefType(d) != 0; d += DefSize) a = Math.Max(a, MemberAlign(d)); return a; }
    static int TypeSize(IntPtr t)
    {
        int size = 0;
        for (IntPtr d = t; DefType(d) != 0; d += DefSize) { int a = MemberAlign(d); size = (size + a - 1) / a * a; size += MemberSize(d); }
        int ta = TypeAlign(t); return (size + ta - 1) / ta * ta;
    }

    // Offset and definition of a named member within a type.
    static bool Member(IntPtr type, string name, out int offset, out IntPtr def)
    {
        offset = 0; def = IntPtr.Zero;
        for (IntPtr d = type; DefType(d) != 0; d += DefSize)
        {
            int a = MemberAlign(d); offset = (offset + a - 1) / a * a;
            if (DefName(d) == name) { def = d; return true; }
            offset += MemberSize(d);
        }
        return false;
    }

    // Controls of a named track's curve ("PositionCurve"/"OrientationCurve") when it has the given constant
    // format, else zero.
    static IntPtr FindTrackControls(IntPtr info, string trackName, string curveName, string wantedFormat)
    {
        if (!Member(fileInfoType, "TrackGroups", out int tgOffset, out IntPtr tgDef)) return IntPtr.Zero;
        int groups = Marshal.ReadInt32(info + tgOffset);
        IntPtr groupRefs = Marshal.ReadIntPtr(info + tgOffset + 4);
        IntPtr groupType = DefRef(tgDef);
        for (int g = 0; g < groups; g++)
        {
            IntPtr group = Marshal.ReadIntPtr(groupRefs + g * 8);
            if (!Member(groupType, "TransformTracks", out int ttOffset, out IntPtr ttDef)) continue;
            int tracks = Marshal.ReadInt32(group + ttOffset);
            IntPtr trackArray = Marshal.ReadIntPtr(group + ttOffset + 4);
            IntPtr trackType = DefRef(ttDef);
            int trackSize = TypeSize(trackType);
            Member(trackType, "Name", out int nameOffset, out _);
            Member(trackType, curveName, out int curveOffset, out IntPtr curveDef);
            for (int i = 0; i < tracks; i++)
            {
                IntPtr track = trackArray + i * trackSize;
                IntPtr namePtr = Marshal.ReadIntPtr(track + nameOffset);
                if (namePtr == IntPtr.Zero || Marshal.PtrToStringAnsi(namePtr) != trackName) continue;
                IntPtr curve = track + curveOffset;
                Member(DefRef(curveDef), "CurveData", out int dataOffset, out _);
                IntPtr dataType = Marshal.ReadIntPtr(curve + dataOffset);
                IntPtr dataObject = Marshal.ReadIntPtr(curve + dataOffset + 8);
                if (dataType == IntPtr.Zero || dataObject == IntPtr.Zero) return IntPtr.Zero;
                if (!DefName(dataType).Contains(wantedFormat)) return IntPtr.Zero;
                if (!Member(dataType, "Controls", out int controlsOffset, out _)) return IntPtr.Zero;
                return dataObject + controlsOffset;
            }
        }
        return IntPtr.Zero;
    }

    static IntPtr FindHipsPositionControls(IntPtr info, out string format)
    {
        format = "missing";
        if (!Member(fileInfoType, "TrackGroups", out int tgOffset, out IntPtr tgDef)) return IntPtr.Zero;
        int groups = Marshal.ReadInt32(info + tgOffset);
        IntPtr groupRefs = Marshal.ReadIntPtr(info + tgOffset + 4);
        IntPtr groupType = DefRef(tgDef);
        for (int g = 0; g < groups; g++)
        {
            IntPtr group = Marshal.ReadIntPtr(groupRefs + g * 8);
            if (!Member(groupType, "TransformTracks", out int ttOffset, out IntPtr ttDef)) continue;
            int tracks = Marshal.ReadInt32(group + ttOffset);
            IntPtr trackArray = Marshal.ReadIntPtr(group + ttOffset + 4);
            IntPtr trackType = DefRef(ttDef);
            int trackSize = TypeSize(trackType);
            Member(trackType, "Name", out int nameOffset, out _);
            Member(trackType, "PositionCurve", out int curveOffset, out IntPtr curveDef);
            for (int i = 0; i < tracks; i++)
            {
                IntPtr track = trackArray + i * trackSize;
                IntPtr namePtr = Marshal.ReadIntPtr(track + nameOffset);
                if (namePtr == IntPtr.Zero || Marshal.PtrToStringAnsi(namePtr) != "Hips") continue;
                IntPtr curve = track + curveOffset;                         // curve2 { variant CurveData }
                Member(DefRef(curveDef), "CurveData", out int dataOffset, out _);
                IntPtr dataType = Marshal.ReadIntPtr(curve + dataOffset);
                IntPtr dataObject = Marshal.ReadIntPtr(curve + dataOffset + 8);
                if (dataType == IntPtr.Zero || dataObject == IntPtr.Zero) { format = "null"; return IntPtr.Zero; }
                format = DefName(dataType);                                  // first member names the format
                if (!format.Contains("D3Constant32f")) return IntPtr.Zero;
                if (!Member(dataType, "Controls", out int controlsOffset, out _)) return IntPtr.Zero;
                return dataObject + controlsOffset;
            }
        }
        return IntPtr.Zero;
    }
}
