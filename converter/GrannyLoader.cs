// Locates granny2_x64.dll next to ForzaTech Studio (FORZATECH_STUDIO environment variable or the default
// install folder) and loads it by full path, so the DllImport("granny2_x64.dll") bindings resolve to it.
using System;
using System.Runtime.InteropServices;

static class GrannyLoader
{
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr LoadLibraryA(string name);
    public static readonly string Path = Load();
    static string Load()
    {
        string studio = Environment.GetEnvironmentVariable("FORZATECH_STUDIO") ?? @"D:\Games\FH2\ForzaTech.Studio";
        string path = System.IO.Path.Combine(studio, "granny2_x64.dll");
        if (LoadLibraryA(path) == IntPtr.Zero) throw new Exception("cannot load " + path);
        return path;
    }
}
