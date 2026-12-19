using System.Runtime.InteropServices;

namespace RemoteAdmin.Server;

/// <summary>Small shell icons for folders and file types.</summary>
internal static class ShellIcons
{
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiSmallIcon = 0x00000001;
    private const uint ShgfiUseFileAttributes = 0x00000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref ShFileInfo fileInfo, uint fileInfoSize, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>
    /// Returns the shell icon for a file name (by extension) or a folder. Uses file attributes
    /// only, so the path does not have to exist locally.
    /// </summary>
    public static Icon? Get(string name, bool isDirectory)
    {
        try
        {
            var info = new ShFileInfo();
            var result = SHGetFileInfo(
                isDirectory ? "folder" : name,
                isDirectory ? FileAttributeDirectory : FileAttributeNormal,
                ref info,
                (uint)Marshal.SizeOf<ShFileInfo>(),
                ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);

            if (result == IntPtr.Zero || info.Icon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                using var icon = Icon.FromHandle(info.Icon);
                return (Icon)icon.Clone();
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }
        catch
        {
            return null;
        }
    }
}
