using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Z8Wall.Services;

/// <summary>
/// Minimal Shell property / thumbnail interop used to read MP4 metadata and
/// generate Explorer-quality thumbnails without third-party dependencies.
/// All members must be called from an STA thread.
/// </summary>
public static class ShellInterop
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellSize
    {
        public int cx;
        public int cy;
    }

    // System.Video.FrameWidth / FrameHeight
    private static readonly PropertyKey PkeyFrameWidth = new()
    {
        FormatId = new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), PropertyId = 3
    };

    private static readonly PropertyKey PkeyFrameHeight = new()
    {
        FormatId = new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), PropertyId = 4
    };

    // System.Media.Duration (100 ns units)
    private static readonly PropertyKey PkeyMediaDuration = new()
    {
        FormatId = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), PropertyId = 3
    };

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
    private interface IShellItem2
    {
        // IShellItem
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IntPtr ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IntPtr psi, uint hint, out int piOrder);

        // IShellItem2
        [PreserveSig] int GetPropertyStore(uint flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(uint flags, [MarshalAs(UnmanagedType.IUnknown)] object punkCreateObject, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, uint flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PropertyKey keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr pbc);
        [PreserveSig] int GetItemType(out Guid ppsi);
        [PreserveSig] int GetBool(ref PropertyKey key, [MarshalAs(UnmanagedType.Bool)] out bool pf);
        [PreserveSig] int GetUInt32(ref PropertyKey key, out uint pui);
        [PreserveSig] int GetUInt64(ref PropertyKey key, out ulong pull);
        [PreserveSig] int GetString(ref PropertyKey key, out IntPtr ppsz);
        [PreserveSig] int GetString(ref PropertyKey key, [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder ppsz, uint cch);
        [PreserveSig] int GetGuid(ref PropertyKey key, out Guid pguid);
        [PreserveSig] int GetInt32(ref PropertyKey key, out int pi);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(ShellSize size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void CreateShellItem(
        string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem2 ppv);

    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void CreateShellImageFactory(
        string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static readonly Guid IidShellItem2 = new("7E9FB0D3-919F-4307-AB2E-9B1860310C93");
    private static readonly Guid IidImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public sealed record MediaProperties(int Width, int Height, double DurationSeconds);

    /// <summary>Reads video dimensions and duration from Windows Explorer's property handlers.</summary>
    public static bool TryGetMediaProperties(string path, out MediaProperties properties)
    {
        properties = new MediaProperties(0, 0, 0);
        IShellItem2? item = null;
        try
        {
            if (!File.Exists(path)) return false;
            var iid = IidShellItem2;
            CreateShellItem(path, IntPtr.Zero, ref iid, out item);
            if (item is null) return false;

            var width = ReadUInt(item, PkeyFrameWidth);
            var height = ReadUInt(item, PkeyFrameHeight);
            var durationRaw = ReadULong(item, PkeyMediaDuration);
            var seconds = durationRaw / 10_000_000.0;

            if (width == 0 && height == 0 && seconds <= 0) return false;
            properties = new MediaProperties(
                width > int.MaxValue ? 0 : (int)width,
                height > int.MaxValue ? 0 : (int)height,
                seconds);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Shell metadata failed for '{Path.GetFileName(path)}': {ex.Message}");
            return false;
        }
        finally
        {
            if (item is not null) Marshal.FinalReleaseComObject(item);
        }
    }

    private static ulong ReadUInt(IShellItem2 item, PropertyKey key)
    {
        try
        {
            if (item.GetUInt64(ref key, out var value) == 0) return value;
        }
        catch
        {
            // Fall through to UInt32.
        }
        try
        {
            if (item.GetUInt32(ref key, out var value) == 0) return value;
        }
        catch
        {
            // Property not present.
        }
        return 0;
    }

    private static ulong ReadULong(IShellItem2 item, PropertyKey key)
    {
        try
        {
            if (item.GetUInt64(ref key, out var value) == 0) return value;
        }
        catch
        {
            // Property not present.
        }
        return 0;
    }

    /// <summary>Asks Explorer's thumbnail provider for a video frame. Returns null when unavailable.</summary>
    public static BitmapSource? TryGetThumbnail(string path, int width, int height)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            if (!File.Exists(path)) return null;
            var iid = IidImageFactory;
            CreateShellImageFactory(path, IntPtr.Zero, ref iid, out factory);
            if (factory is null) return null;

            var size = new ShellSize { cx = width, cy = height };
            // SIIGBF_THUMBNAILONLY (0x8) | SIIGBF_BIGGERSIZEOK (0x1)
            var hr = factory.GetImage(size, 0x8 | 0x1, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Shell thumbnail failed for '{Path.GetFileName(path)}': {ex.Message}");
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.FinalReleaseComObject(factory);
        }
    }
}
