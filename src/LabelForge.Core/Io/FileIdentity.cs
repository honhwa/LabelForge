using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LabelForge.Core.Io;

/// <summary>Checks a proposed destination against an input before replacing a file.</summary>
public static class FileIdentity
{
    public static bool SamePath(string path, string other) =>
        string.Equals(Path.GetFullPath(path), Path.GetFullPath(other), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool SameFile(string path, string other)
    {
        string first = Path.GetFullPath(path);
        string second = Path.GetFullPath(other);
        if (SamePath(first, second))
        {
            return true;
        }

        if (!File.Exists(first) || !File.Exists(second)) return false;
        if (!OperatingSystem.IsWindows())
        {
            return ResolveLinks(first) == ResolveLinks(second);
        }

        // Hard links, short names and paths through junctions can all differ as strings.
        // Compare the volume and 128-bit file ID while both handles are open.
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        using var a = File.OpenHandle(first, FileMode.Open, FileAccess.Read, share);
        using var b = File.OpenHandle(second, FileMode.Open, FileAccess.Read, share);
        return ReadId(a) == ReadId(b);
    }

    private static string ResolveLinks(string path)
    {
        string current = Path.GetPathRoot(path)!;
        foreach (string part in path[current.Length..].Split(Path.DirectorySeparatorChar))
        {
            string next = Path.Combine(current, part);
            current = File.ResolveLinkTarget(next, returnFinalTarget: true)?.FullName ?? next;
        }

        return current;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileId(ulong Volume, ulong Low, ulong High);

    private static FileId ReadId(SafeFileHandle handle)
    {
        const int fileIdInfo = 18;
        if (!GetFileInformationByHandleEx(handle, fileIdInfo, out FileId id, Marshal.SizeOf<FileId>()))
        {
            throw new IOException("Could not verify file identity.", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return id;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file, int infoClass, out FileId info, int size);
}
