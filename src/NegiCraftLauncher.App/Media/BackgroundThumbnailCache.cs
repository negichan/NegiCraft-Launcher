using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NegiCraftLauncher.App.Media;

/// <summary>Shares small, static posters without keeping additional video players alive.</summary>
public static class BackgroundThumbnailCache
{
    private const int Edge = 384;
    private const int Capacity = 48;
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly object Sync = new();
    private static readonly Dictionary<string, BitmapSource> Cache = new();
    private static readonly LinkedList<string> Recent = new();
    private static readonly Dictionary<string, Task<BitmapSource?>> Pending = new();

    public static Task<BitmapSource?> GetAsync(string path, bool video) => Task.Run(async () =>
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            var key = $"{file.FullName.ToUpperInvariant()}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{video}";
            Task<BitmapSource?> pending;
            lock (Sync)
            {
                if (Cache.TryGetValue(key, out var image))
                {
                    Recent.Remove(key);
                    Recent.AddFirst(key);
                    return image;
                }
                if (!Pending.TryGetValue(key, out pending!))
                {
                    // Start outside the lock's synchronous continuation path.
                    pending = Task.Run(() => LoadAsync(file.FullName, video));
                    Pending.Add(key, pending);
                }
            }
            BitmapSource? result;
            try { result = await pending.ConfigureAwait(false); }
            catch (Exception) { result = null; }
            lock (Sync)
            {
                if (Pending.TryGetValue(key, out var current) && ReferenceEquals(current, pending))
                    Pending.Remove(key);
                if (result is not null)
                {
                    Cache[key] = result;
                    Recent.Remove(key);
                    Recent.AddFirst(key);
                    while (Recent.Count > Capacity)
                    {
                        Cache.Remove(Recent.Last!.Value);
                        Recent.RemoveLast();
                    }
                }
            }
            return result;
        }
        catch (Exception) { return null; }
    });

    private static async Task<BitmapSource?> LoadAsync(string path, bool video)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 直接走资源管理器的 IShellItemImageFactory（Win32 COM），不再引用 WinRT Windows.Storage。
            var shellImage = LoadShellThumbnail(path);
            if (shellImage is not null) return shellImage;
            if (!video)
            {
                using var stream = File.OpenRead(path);
                return Decode(stream);
            }
            return null;
        }
        finally { Gate.Release(); }
    }

    private static BitmapSource Decode(Stream stream)
    {
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(Edge, frame.PixelWidth);
        else image.DecodePixelHeight = Math.Min(Edge, frame.PixelHeight);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource? LoadShellThumbnail(string path)
    {
        var itemId = Guid.Parse("43826d1e-e718-42ee-bc55-a1e261c37bfe"); // IShellItem
        var factoryId = Guid.Parse("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IShellItemImageFactory
        IntPtr item = IntPtr.Zero, factory = IntPtr.Zero;
        try
        {
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, itemId, out item) < 0 || item == IntPtr.Zero)
                return null;
            if (Marshal.QueryInterface(item, in factoryId, out factory) < 0 || factory == IntPtr.Zero)
                return null;
            var shellFactory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(factory);
            // SIIGBF_THUMBNAILONLY (0x08)：拒绝图标回退，否则损坏的 .png 会拿到关联应用的图标冒充预览。
            const int siigbfThumbnailOnly = 0x08;
            if (shellFactory.GetImage(new NativeSize(Edge, Edge), siigbfThumbnailOnly, out var hbitmap) < 0 ||
                hbitmap == IntPtr.Zero)
                return null;
            try
            {
                var bitmap = Imaging.CreateBitmapSourceFromHBitmap(
                    hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (bitmap.PixelWidth <= Edge && bitmap.PixelHeight <= Edge)
                {
                    bitmap.Freeze();
                    return bitmap;
                }
                var factor = Math.Min((double)Edge / bitmap.PixelWidth, (double)Edge / bitmap.PixelHeight);
                var scaled = new TransformedBitmap(bitmap, new ScaleTransform(factor, factor));
                scaled.Freeze();
                return scaled;
            }
            finally { DeleteObject(hbitmap); }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (item != IntPtr.Zero) Marshal.Release(item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width, Height;
        public NativeSize(int width, int height) { Width = width; Height = height; }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, Guid riid, out IntPtr ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
