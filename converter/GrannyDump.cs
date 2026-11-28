// Walks a Granny (.gr2) file's data tree through granny2_x64.dll (ForzaTech Studio's copy) and prints it,
// so driver animation files from different games can be compared.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

static class GrannyDump
{
    const string Dll = "granny2_x64.dll";  // loaded from the ForzaTech Studio folder by GrannyLoader
    static readonly string DllPath = GrannyLoader.Path;
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr GrannyReadEntireFile([MarshalAs(UnmanagedType.LPStr)] string fileName);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr GrannyGetFileInfo(IntPtr file);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void GrannyFreeFile(IntPtr file);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr LoadLibraryA(string name);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

    static int depthLimit = 7;
    static HashSet<(long, long)> seen = new();

    public static void Run(string[] files)
    {
        IntPtr module = LoadLibraryA(DllPath);
        IntPtr fileInfoType = Marshal.ReadIntPtr(GetProcAddress(module, "GrannyFileInfoType"));  // exported variable holding the type pointer
        Console.WriteLine("GrannyFileInfoType export at " + fileInfoType);
        { var b = new byte[160]; Marshal.Copy(fileInfoType, b, 0, 160); Console.WriteLine("  raw: " + BitConverter.ToString(b).Replace("-", " ")); }
        foreach (var f in files)
        {
            Console.WriteLine("== " + f);
            IntPtr file = GrannyReadEntireFile(f);
            if (file == IntPtr.Zero) { Console.WriteLine("  cannot read"); continue; }
            IntPtr info = GrannyGetFileInfo(file);
            seen.Clear();
            Dump(fileInfoType, info, "  ", 0);
            GrannyFreeFile(file);
        }
    }

    // granny_data_type_definition (64-bit): int32 Type; pad; char* Name; def* ReferenceType; int32 ArrayWidth; int32 Extra[3]; pad; uintptr Ignored
    const int DefSize = 44;  // 64-bit Granny packs pointers at 4-byte alignment
    static int DefType(IntPtr d) => Marshal.ReadInt32(d);
    static string DefName(IntPtr d) { IntPtr p = Marshal.ReadIntPtr(d + 4); return p == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(p)!; }
    static IntPtr DefRef(IntPtr d) => Marshal.ReadIntPtr(d + 12);
    static int DefWidth(IntPtr d) => Marshal.ReadInt32(d + 20);

    static int MemberSize(IntPtr d)
    {
        int w = Math.Max(1, DefWidth(d));
        switch (DefType(d))
        {
            case 1: return TypeSize(DefRef(d));
            case 2: return 8;
            case 3: return 12;
            case 4: return 12;
            case 5: return 16;
            case 7: return 20;
            case 8: return 8;
            case 9: return 68;
            case 10: return 4 * w; case 11: return w; case 12: return w; case 13: return w; case 14: return w;
            case 15: return 2 * w; case 16: return 2 * w; case 17: return 2 * w; case 18: return 2 * w;
            case 19: return 4 * w; case 20: return 4 * w; case 21: return 2 * w; case 22: return 8;
            default: return 0;
        }
    }
    static int MemberAlign(IntPtr d)
    {
        switch (DefType(d))
        {
            case 1: return TypeAlign(DefRef(d));
            case 2: case 3: case 4: case 5: case 7: case 8: case 22: return 4;
            case 9: case 10: case 19: case 20: return 4;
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

    static void Dump(IntPtr type, IntPtr obj, string indent, int depth)
    {
        if (type == IntPtr.Zero || obj == IntPtr.Zero || depth > depthLimit) return;
        if (!seen.Add((obj.ToInt64(), type.ToInt64()))) { Console.WriteLine(indent + "(seen)"); return; }
        int offset = 0;
        for (IntPtr d = type; DefType(d) != 0; d += DefSize)
        {
            int a = MemberAlign(d); offset = (offset + a - 1) / a * a;
            IntPtr p = obj + offset;
            string name = DefName(d); int kind = DefType(d); int w = Math.Max(1, DefWidth(d));
            switch (kind)
            {
                case 1: Console.WriteLine(indent + name + " (inline)"); Dump(DefRef(d), p, indent + "  ", depth + 1); break;
                case 2: { IntPtr r = Marshal.ReadIntPtr(p); Console.WriteLine(indent + name + " -> " + (r == IntPtr.Zero ? "null" : "")); if (r != IntPtr.Zero) Dump(DefRef(d), r, indent + "  ", depth + 1); break; }
                case 3: { int n = Marshal.ReadInt32(p); IntPtr arr = Marshal.ReadIntPtr(p + 4); Console.WriteLine(indent + name + " [" + n + "]"); int es = TypeSize(DefRef(d)); for (int i = 0; i < Math.Min(n, 400); i++) { Console.WriteLine(indent + "  [" + i + "]"); Dump(DefRef(d), arr + i * es, indent + "    ", depth + 1); } break; }
                case 4: { int n = Marshal.ReadInt32(p); IntPtr arr = Marshal.ReadIntPtr(p + 4); Console.WriteLine(indent + name + " [" + n + " refs]"); for (int i = 0; i < Math.Min(n, 400); i++) { IntPtr r = Marshal.ReadIntPtr(arr + i * 8); Console.WriteLine(indent + "  [" + i + "]"); Dump(DefRef(d), r, indent + "    ", depth + 1); } break; }
                case 5: { IntPtr vt = Marshal.ReadIntPtr(p); IntPtr vo = Marshal.ReadIntPtr(p + 8); Console.WriteLine(indent + name + " (variant)" + (vo == IntPtr.Zero ? " null" : "")); if (vo != IntPtr.Zero) Dump(vt, vo, indent + "  ", depth + 1); break; }
                case 7: { IntPtr vt = Marshal.ReadIntPtr(p); int n = Marshal.ReadInt32(p + 8); IntPtr arr = Marshal.ReadIntPtr(p + 12); Console.WriteLine(indent + name + " (variant array " + n + ")"); if (vt != IntPtr.Zero) { int es = TypeSize(vt); for (int i = 0; i < Math.Min(n, 20); i++) Dump(vt, arr + i * es, indent + "  ", depth + 1); } break; }
                case 8: { IntPtr s = Marshal.ReadIntPtr(p); Console.WriteLine(indent + name + " = \"" + (s == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(s)) + "\""); break; }
                case 9: { var sb = new StringBuilder(); sb.Append(indent + name + " = transform flags " + Marshal.ReadInt32(p) + " pos ("); for (int i = 0; i < 3; i++) sb.Append(F(p + 4 + i * 4) + (i < 2 ? "," : "")); sb.Append(") orient ("); for (int i = 0; i < 4; i++) sb.Append(F(p + 16 + i * 4) + (i < 3 ? "," : "")); sb.Append(") scale ("); for (int i = 0; i < 9; i++) sb.Append(F(p + 32 + i * 4) + (i < 8 ? "," : "")); sb.Append(")"); Console.WriteLine(sb); break; }
                case 10: { var sb = new StringBuilder(indent + name + " ="); for (int i = 0; i < Math.Min(w, 16); i++) sb.Append(" " + F(p + i * 4)); Console.WriteLine(sb); break; }
                case 19: case 20: { var sb = new StringBuilder(indent + name + " ="); for (int i = 0; i < Math.Min(w, 16); i++) sb.Append(" " + Marshal.ReadInt32(p + i * 4)); Console.WriteLine(sb); break; }
                case 11: case 12: case 13: case 14: { var sb = new StringBuilder(indent + name + " ="); for (int i = 0; i < Math.Min(w, 16); i++) sb.Append(" " + Marshal.ReadByte(p + i)); Console.WriteLine(sb); break; }
                case 15: case 16: case 17: case 18: case 21: { var sb = new StringBuilder(indent + name + " ="); for (int i = 0; i < Math.Min(w, 16); i++) sb.Append(" " + Marshal.ReadInt16(p + i * 2)); Console.WriteLine(sb); break; }
                default: Console.WriteLine(indent + name + " (type " + kind + ")"); break;
            }
            offset += MemberSize(d);
        }
    }
    static string F(IntPtr p) => BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(p)), 0).ToString("0.####");
}
