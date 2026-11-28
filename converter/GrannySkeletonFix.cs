// FH3 poses the steering wheel from two bones of the car's Granny skeleton (scene/<car>_skeleton.gr2):
// boneSteeringWheel (child of root_boneSteeringWheel) and boneSteeringWheelSpindle (its child). FM5/FH2
// skeletons only have root_boneSteeringWheel, so FH3 draws the wheel somewhere else. This appends the two
// bones, placed at the modelbin skeleton's boneSteeringWheelSpindle (the wheel mesh's pivot), through
// granny2_x64.dll's data tree, and writes the file back.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

static class GrannySkeletonFix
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

    // `spindle` is the modelbin skeleton's boneSteeringWheelSpindle matrix (rows = axes, row 4 = position).
    // Returns "added", "present" or an error text.
    public static string AddSteeringWheelBones(string input, string output, Matrix4x4 spindle)
    {
        Init();
        IntPtr file = GrannyReadEntireFile(input);
        if (file == IntPtr.Zero) return "cannot read";
        try
        {
            IntPtr info = GrannyGetFileInfo(file);
            if (!Member(fileInfoType, "Skeletons", out int skOffset, out IntPtr skDef)) return "no Skeletons member";
            int skeletons = Marshal.ReadInt32(info + skOffset);
            if (skeletons < 1) return "no skeleton";
            IntPtr skeleton = Marshal.ReadIntPtr(Marshal.ReadIntPtr(info + skOffset + 4));
            IntPtr skeletonType = DefRef(skDef);
            if (!Member(skeletonType, "Bones", out int bonesOffset, out IntPtr bonesDef)) return "no Bones member";
            IntPtr boneType = DefRef(bonesDef);
            int boneSize = TypeSize(boneType);
            int count = Marshal.ReadInt32(skeleton + bonesOffset);
            IntPtr bones = Marshal.ReadIntPtr(skeleton + bonesOffset + 4);
            Member(boneType, "Name", out int nameOff, out _);
            Member(boneType, "ParentIndex", out int parentOff, out _);
            Member(boneType, "Transform", out int localOff, out _);
            Member(boneType, "InverseWorldTransform", out int invOff, out _);
            Member(boneType, "LODError", out int lodOff, out _);
            int rootWheel = -1;
            for (int i = 0; i < count; i++)
            {
                string? name = Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(bones + i * boneSize + nameOff));
                if (name == "boneSteeringWheel") return "present";
                if (name == "root_boneSteeringWheel") rootWheel = i;
            }
            if (rootWheel < 0) return "no root_boneSteeringWheel";

            // Parent (root_boneSteeringWheel) world pose: its parents are identity in every car seen.
            IntPtr parent = bones + rootWheel * boneSize;
            var parentPos = new Vector3(F(parent + localOff + 4), F(parent + localOff + 8), F(parent + localOff + 12));
            var parentRot = new Quaternion(F(parent + localOff + 16), F(parent + localOff + 20), F(parent + localOff + 24), F(parent + localOff + 28));
            float lodError = F(parent + lodOff);

            // Wheel world pose from the modelbin matrix (row-vector convention): rotation rows, position row 4.
            var rows = Matrix4x4.Transpose(spindle); rows.M14 = rows.M24 = rows.M34 = 0; rows.M41 = rows.M42 = rows.M43 = 0; rows.M44 = 1;
            var worldRot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rows)); // quaternion of R^T (validated on the Atom)
            var worldPos = new Vector3(spindle.M41, spindle.M42, spindle.M43);
            var inverseParent = Quaternion.Inverse(parentRot);
            var localPos = Vector3.Transform(worldPos - parentPos, inverseParent);
            var localRot = Quaternion.Normalize(Quaternion.Concatenate(worldRot, inverseParent)); // parent^-1 * world
            // Inverse world 4x4 for Granny (row-major, translation in row 4): [R^T ; -p R^T].
            var r = spindle; r.M41 = r.M42 = r.M43 = 0; r.M14 = r.M24 = r.M34 = 0; r.M44 = 1;
            var rt = Matrix4x4.Transpose(r);
            var pInv = -Vector3.Transform(worldPos, rt);   // row vector times R^T
            var inverseWorld = rt; inverseWorld.M41 = pInv.X; inverseWorld.M42 = pInv.Y; inverseWorld.M43 = pInv.Z; inverseWorld.M44 = 1;

            IntPtr array = Marshal.AllocHGlobal((count + 2) * boneSize);
            var copy = new byte[count * boneSize];
            Marshal.Copy(bones, copy, 0, copy.Length);
            Marshal.Copy(copy, 0, array, copy.Length);
            for (int k = 0; k < 2; k++)
            {
                IntPtr bone = array + (count + k) * boneSize;
                var zero = new byte[boneSize]; Marshal.Copy(zero, 0, bone, boneSize);
                Marshal.WriteIntPtr(bone + nameOff, Marshal.StringToHGlobalAnsi(k == 0 ? "boneSteeringWheel" : "boneSteeringWheelSpindle"));
                Marshal.WriteInt32(bone + parentOff, k == 0 ? rootWheel : count);
                // transform: flags, pos[3], orient[4], scaleshear[9]
                Marshal.WriteInt32(bone + localOff, k == 0 ? 3 : 0);
                W(bone + localOff + 4, k == 0 ? localPos : Vector3.Zero);
                var q = k == 0 ? localRot : Quaternion.Identity;
                WF(bone + localOff + 16, q.X); WF(bone + localOff + 20, q.Y); WF(bone + localOff + 24, q.Z); WF(bone + localOff + 28, q.W);
                float[] identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
                for (int i = 0; i < 9; i++) WF(bone + localOff + 32 + i * 4, identity[i]);
                float[] inv = { inverseWorld.M11, inverseWorld.M12, inverseWorld.M13, inverseWorld.M14, inverseWorld.M21, inverseWorld.M22, inverseWorld.M23, inverseWorld.M24,
                                inverseWorld.M31, inverseWorld.M32, inverseWorld.M33, inverseWorld.M34, inverseWorld.M41, inverseWorld.M42, inverseWorld.M43, inverseWorld.M44 };
                for (int i = 0; i < 16; i++) WF(bone + invOff + i * 4, inv[i]);
                WF(bone + lodOff, lodError);
            }
            Marshal.WriteInt32(skeleton + bonesOffset, count + 2);
            Marshal.WriteIntPtr(skeleton + bonesOffset + 4, array);

            IntPtr writer = GrannyBeginFileDataTreeWriting(fileInfoType, info, 0, 0);
            bool ok = GrannyWriteDataTreeToFile(writer, GrannyGetFileTypeTag(file), thisPlatform, output, 1);
            GrannyEndFileDataTreeWriting(writer);
            return ok ? "added" : "write failed";
        }
        finally { GrannyFreeFile(file); }
    }

    // FH3 drives the player's steering wheel from the driver rig, whose wheel anchor bone
    // (root_boneSteeringWheel) sits at (0, 1.8681, 0.33) like in every FH3 car skeleton; the car contributes
    // only boneSteeringWheel's offset from that anchor. FM5/FH2 skeletons place the anchor elsewhere, so the
    // wheel is drawn displaced by the difference. This moves the anchor to the standard position and
    // compensates its children, leaving every world pose unchanged. Returns "moved", "standard" or an error.
    public static string NormalizeSteeringAnchor(string input, string output)
    {
        Init();
        IntPtr file = GrannyReadEntireFile(input);
        if (file == IntPtr.Zero) return "cannot read";
        try
        {
            IntPtr info = GrannyGetFileInfo(file);
            if (!Member(fileInfoType, "Skeletons", out int skOffset, out IntPtr skDef)) return "no Skeletons member";
            if (Marshal.ReadInt32(info + skOffset) < 1) return "no skeleton";
            IntPtr skeleton = Marshal.ReadIntPtr(Marshal.ReadIntPtr(info + skOffset + 4));
            IntPtr skeletonType = DefRef(skDef);
            if (!Member(skeletonType, "Bones", out int bonesOffset, out IntPtr bonesDef)) return "no Bones member";
            IntPtr boneType = DefRef(bonesDef);
            int boneSize = TypeSize(boneType);
            int count = Marshal.ReadInt32(skeleton + bonesOffset);
            IntPtr bones = Marshal.ReadIntPtr(skeleton + bonesOffset + 4);
            Member(boneType, "Name", out int nameOff, out _);
            Member(boneType, "ParentIndex", out int parentOff, out _);
            Member(boneType, "Transform", out int localOff, out _);
            int anchor = -1;
            for (int i = 0; i < count && anchor < 0; i++)
                if (Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(bones + i * boneSize + nameOff)) == "root_boneSteeringWheel") anchor = i;
            if (anchor < 0) return "no root_boneSteeringWheel";
            IntPtr a = bones + anchor * boneSize;
            var pos = new Vector3(F(a + localOff + 4), F(a + localOff + 8), F(a + localOff + 12));
            var standard = new Vector3(0, 1.8681f, 0.33f);
            var delta = standard - pos;
            if (delta.Length() < 0.001f) return "standard";
            var rot = new Quaternion(F(a + localOff + 16), F(a + localOff + 20), F(a + localOff + 24), F(a + localOff + 28));
            W(a + localOff + 4, standard);
            // Children keep their world pose: their local offset loses the anchor's move (in the anchor's frame).
            // The anchor's own inverse world matrix (rows = R^T, last row = -p R^T) follows its new position.
            Member(boneType, "InverseWorldTransform", out int invOffAnchor, out _);
            var anchorRot = Matrix4x4.CreateFromQuaternion(rot);
            var anchorInverseTranslation = -Vector3.Transform(standard, Matrix4x4.Transpose(anchorRot));
            WF(a + invOffAnchor + 12 * 4, anchorInverseTranslation.X); WF(a + invOffAnchor + 13 * 4, anchorInverseTranslation.Y); WF(a + invOffAnchor + 14 * 4, anchorInverseTranslation.Z);
            var localDelta = Vector3.Transform(delta, Quaternion.Inverse(rot));
            for (int i = 0; i < count; i++)
            {
                if (Marshal.ReadInt32(bones + i * boneSize + parentOff) != anchor) continue;
                IntPtr c = bones + i * boneSize;
                var cp = new Vector3(F(c + localOff + 4), F(c + localOff + 8), F(c + localOff + 12));
                W(c + localOff + 4, cp - localDelta);
            }
            IntPtr writer = GrannyBeginFileDataTreeWriting(fileInfoType, info, 0, 0);
            bool ok = GrannyWriteDataTreeToFile(writer, GrannyGetFileTypeTag(file), thisPlatform, output, 1);
            GrannyEndFileDataTreeWriting(writer);
            return ok ? "moved" : "write failed";
        }
        finally { GrannyFreeFile(file); }
    }

    static float F(IntPtr p) => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p));
    static void WF(IntPtr p, float v) => Marshal.WriteInt32(p, BitConverter.SingleToInt32Bits(v));
    static void W(IntPtr p, Vector3 v) { WF(p, v.X); WF(p + 4, v.Y); WF(p + 8, v.Z); }

    // --- data tree layout (same rules as GrannyRetarget) ---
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
}
