using System.Runtime.InteropServices;

namespace WharfBeing.Native;

/// <summary>
/// Shell icon extraction: asks the shell for the jumbo (256 px) image list entry so app icons are
/// crisp on any DPI. Returns an HICON the caller must destroy.
/// </summary>
internal static class ShellIcon
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiSysIconIndex = 0x000040000;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const int ShilJumbo = 4;
    private const int ShilExtraLarge = 2;
    private const uint IldTransparent = 0x00000001;

    private static readonly Guid IidImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr HIcon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(
        string path,
        uint fileAttributes,
        ref ShFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("shell32.dll", EntryPoint = "#727")]
    private static extern int SHGetImageList(int imageList, ref Guid iid, out IntPtr imageListHandle);

    [DllImport("comctl32.dll")]
    private static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);

    /// <summary>
    /// Extracts the shell icon for <paramref name="path"/>. <paramref name="sizePx"/> only selects the
    /// source image list; the returned HICON carries the shell's own bitmap.
    /// </summary>
    internal static bool TryExtract(string path, int sizePx, out IntPtr hIcon)
    {
        hIcon = IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var info = new ShFileInfo();
        uint flags = ShgfiSysIconIndex | ShgfiIcon | (sizePx <= 16 ? 0x1u : ShgfiLargeIcon);
        IntPtr result = SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), flags);
        if (result == IntPtr.Zero)
        {
            return false;
        }

        // Prefer the jumbo list for big tiles, extra-large for the compact rows.
        int listKind = sizePx >= 48 ? ShilJumbo : ShilExtraLarge;
        Guid iid = IidImageList;
        if (SHGetImageList(listKind, ref iid, out IntPtr imageList) == 0 && imageList != IntPtr.Zero)
        {
            IntPtr fromList = ImageList_GetIcon(imageList, info.IconIndex, IldTransparent);
            if (fromList != IntPtr.Zero)
            {
                hIcon = fromList;
                return true;
            }
        }

        if (info.HIcon != IntPtr.Zero)
        {
            hIcon = info.HIcon;
            return true;
        }

        return false;
    }

    /// <summary>Generic file icon, for paths that no longer exist (uninstalled apps).</summary>
    internal static bool TryExtractGeneric(out IntPtr hIcon)
    {
        var info = new ShFileInfo();
        IntPtr result = SHGetFileInfoW(
            ".exe",
            0x20,
            ref info,
            (uint)Marshal.SizeOf<ShFileInfo>(),
            ShgfiUseFileAttributes | ShgfiIcon | ShgfiLargeIcon);
        hIcon = info.HIcon;
        return result != IntPtr.Zero && hIcon != IntPtr.Zero;
    }
}
