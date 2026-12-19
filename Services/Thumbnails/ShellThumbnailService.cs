using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShiJing.Utils.Logger;

namespace ShiJing.Services.Thumbnails
{
    /// <summary>
    /// 读取 Windows 资源管理器中展示的文件缩略图（Shell 缩略图）。
    ///
    /// 视频缩略图由系统缩略图处理程序生成（依赖已安装的解码器），
    /// 因此当卡片既没有用户指定的关键截图、也没有配套封面图时，
    /// 可以回退到“文件夹里看到的那张图”，与资源管理器保持一致。
    ///
    /// 说明：
    /// - 使用 IShellItemImageFactory.GetImage，并带 SIIGBF_THUMBNAILONLY，拿不到真缩略图时返回 null，
    ///   不会退化为文件图标（卡片会显示占位图）。
    /// - 解码在后台线程完成，返回的 ImageSource 已 Freeze，可安全用于 UI 线程。
    /// </summary>
    public static class ShellThumbnailService
    {
        /// <summary>默认请求的缩略图边长（像素）。</summary>
        public const int DefaultSize = 512;

        /// <summary>
        /// 在后台线程读取指定文件的系统缩略图；文件不存在、系统不支持或解码失败时返回 null。
        /// </summary>
        public static async Task<ImageSource?> LoadAsync(
            string filePath,
            int size = DefaultSize,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            try
            {
                return await Task.Run(
                        () => Load(filePath, size, cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取系统缩略图失败：{filePath}，{ex.Message}");
                return null;
            }
        }

        private static ImageSource? Load(string filePath, int size, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var requestSize = new NativeSize
            {
                Width = Math.Max(1, size),
                Height = Math.Max(1, size),
            };

            IShellItemImageFactory? factory = null;

            try
            {
                var interfaceId = typeof(IShellItemImageFactory).GUID;
                var hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, ref interfaceId, out var shellItem);
                if (hr != 0 || shellItem is not IShellItemImageFactory created)
                    return null;

                factory = created;

                // 首选真正的缩略图（ThumbnailOnly 拿不到时会直接失败，不会返回图标）。
                // 带上 BiggerSizeOk，避免某些系统 / 格式下因缓存尺寸不匹配而直接失败，
                // 返回的图再由 LimitSize 缩放回请求尺寸。
                var thumbnail = TryGetImage(
                    factory,
                    requestSize,
                    ShellItemImageFlags.ThumbnailOnly | ShellItemImageFlags.BiggerSizeOk);
                if (thumbnail is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return thumbnail;
                }

                // 部分系统 / 文件类型下 ThumbnailOnly 会失败（例如缩略图缓存不可用），
                // 此时退回普通请求；但若返回的只是文件图标，则视为没有缩略图，交给占位图。
                var fallback = TryGetImage(factory, requestSize, ShellItemImageFlags.ResizeToFit);
                if (fallback is null)
                    return null;

                var icon = TryGetImage(factory, requestSize, ShellItemImageFlags.IconOnly);
                if (icon is not null && IsSameImage(fallback, icon))
                    return null;

                cancellationToken.ThrowIfCancellationRequested();
                return fallback;
            }
            finally
            {
                if (factory is not null)
                    Marshal.ReleaseComObject(factory);
            }
        }

        /// <summary>按指定标志向 Shell 索取一张位图；失败或没有图片时返回 null。</summary>
        private static BitmapSource? TryGetImage(
            IShellItemImageFactory factory,
            NativeSize size,
            ShellItemImageFlags flags)
        {
            var hBitmap = IntPtr.Zero;
            try
            {
                var hr = factory.GetImage(size, flags, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                    return null;

                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();

                var resized = LimitSize(source, Math.Max(size.Width, size.Height));
                if (!resized.IsFrozen)
                    resized.Freeze();
                return resized;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                    DeleteObject(hBitmap);
            }
        }

        /// <summary>把超过请求尺寸的图（BiggerSizeOk 可能返回更大缓存图）缩放到指定边长以内。</summary>
        private static BitmapSource LimitSize(BitmapSource source, int maxSize)
        {
            var longest = Math.Max(source.PixelWidth, source.PixelHeight);
            if (longest <= maxSize || longest == 0)
                return source;

            var scale = (double)maxSize / longest;
            return new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }

        /// <summary>判断两张位图是否像素完全相同（用于识别 Shell 退回的文件图标）。</summary>
        private static bool IsSameImage(BitmapSource first, BitmapSource second)
        {
            if (first.PixelWidth != second.PixelWidth || first.PixelHeight != second.PixelHeight)
                return false;

            var firstPixels = ToBgra32(first);
            var secondPixels = ToBgra32(second);
            var stride = firstPixels.PixelWidth * 4;
            var length = stride * firstPixels.PixelHeight;

            var firstBuffer = new byte[length];
            var secondBuffer = new byte[length];
            firstPixels.CopyPixels(firstBuffer, stride, 0);
            secondPixels.CopyPixels(secondBuffer, stride, 0);

            return firstBuffer.AsSpan().SequenceEqual(secondBuffer);
        }

        private static BitmapSource ToBgra32(BitmapSource source) =>
            source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            IntPtr bindContext,
            ref Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out object? shellItem);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;
        }

        [Flags]
        private enum ShellItemImageFlags : uint
        {
            /// <summary>按请求尺寸缩放并保持宽高比。</summary>
            ResizeToFit = 0x00,

            /// <summary>允许返回比请求尺寸更大的缓存图。</summary>
            BiggerSizeOk = 0x01,

            /// <summary>只返回文件图标，用于识别 Shell 是否退回了图标。</summary>
            IconOnly = 0x04,

            /// <summary>只返回真正的缩略图，没有时直接失败（不会返回图标）。</summary>
            ThumbnailOnly = 0x08,
        }

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(NativeSize size, ShellItemImageFlags flags, out IntPtr hBitmap);
        }
    }
}
