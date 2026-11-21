using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShiJing.Model.Video;
using ShiJing.Utils.Logger;

namespace ShiJing.Services
{
    /// <summary>
    /// 视频文件服务：扫描文件夹、读取视频基本信息、在后台线程加载 / 解码缩略图。
    /// 缩略图来自本地图片（帧截图或配套封面）；从视频流抓帧需要额外接入 FFmpeg / MediaFoundation，
    /// 抓取后把图片路径写入 VideoItem.ThumbnailPath 即可，本服务的其余部分无需改动。
    /// </summary>
    public class VideoFileService
    {
        /// <summary>支持的视频格式。</summary>
        public static readonly string[] SupportedExtensions =
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".ts", ".m4v", ".webm", ".3gp",
        };

        /// <summary>缩略图图片格式。</summary>
        public static readonly string[] ThumbnailExtensions =
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif",
        };

        /// <summary>解码缩略图时的默认宽度（像素），避免按原图尺寸占用过多内存。</summary>
        public const int DefaultThumbnailDecodeWidth = 480;

        /// <summary>
        /// 可选的缩略图查找目录（例如应用自己的帧截图缓存目录），优先级高于视频所在目录。
        /// </summary>
        public string? ThumbnailDirectory { get; set; }

        /// <summary>
        /// 扫描文件夹，按修改时间倒序返回视频项。只查找缩略图文件路径，不做图片解码，
        /// 解码交给 VideoCardControl 按需在后台线程完成。
        /// </summary>
        public async Task<IReadOnlyList<VideoItem>> ScanFolderAsync(
            string folder,
            bool includeSubdirectories = false,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return Array.Empty<VideoItem>();

            return await Task.Run(() =>
            {
                var items = new List<VideoItem>();
                var option = includeSubdirectories
                    ? SearchOption.AllDirectories
                    : SearchOption.TopDirectoryOnly;

                try
                {
                    foreach (var path in Directory.EnumerateFiles(folder, "*.*", option))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsSupported(path))
                            continue;

                        var item = VideoItem.FromFile(path);
                        item.ThumbnailPath = FindThumbnailPath(item);
                        items.Add(item);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warning($"扫描视频文件夹中断：{folder}，{ex.Message}");
                }

                return (IReadOnlyList<VideoItem>)items
                    .OrderByDescending(item => item.ModifiedTime)
                    .ToList();
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 加载单个视频：读取基本信息 + 查找并解码配套缩略图。
        /// thumbnailPath 为空时按 FindThumbnailPath 的规则自动查找。
        /// </summary>
        public async Task<VideoItem> LoadAsync(
            string filePath,
            string? thumbnailPath = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("视频路径不能为空", nameof(filePath));

            var item = VideoItem.FromFile(filePath);
            var path = string.IsNullOrWhiteSpace(thumbnailPath)
                ? FindThumbnailPath(item)
                : thumbnailPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return item;

            item.ThumbnailPath = path;
            item.Thumbnail = await LoadThumbnailAsync(path!, DefaultThumbnailDecodeWidth, cancellationToken)
                .ConfigureAwait(false);
            return item;
        }

        /// <summary>
        /// 在后台线程加载并冻结一张图片，返回的 ImageSource 可安全用于 UI 线程。
        /// 文件不存在或解码失败时返回 null（卡片自动显示占位图）。
        /// </summary>
        public static async Task<ImageSource?> LoadThumbnailAsync(
            string imagePath,
            int decodeWidth = DefaultThumbnailDecodeWidth,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                return null;

            try
            {
                return await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    if (decodeWidth > 0)
                        bitmap.DecodePixelWidth = decodeWidth;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"缩略图加载失败：{imagePath}，{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 缩略图查找顺序：ThumbnailDirectory → 视频同目录 → 同目录 thumbnails 子目录，
        /// 文件名与视频同名（不含扩展名）。
        /// </summary>
        public string? FindThumbnailPath(VideoItem item)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.FileName))
                return null;

            var name = Path.GetFileNameWithoutExtension(item.FileName);
            if (string.IsNullOrWhiteSpace(name))
                return null;

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(ThumbnailDirectory))
                AddCandidates(candidates, ThumbnailDirectory!, name);

            var videoDirectory = Path.GetDirectoryName(item.FilePath);
            if (!string.IsNullOrWhiteSpace(videoDirectory))
            {
                AddCandidates(candidates, videoDirectory!, name);
                AddCandidates(candidates, Path.Combine(videoDirectory!, "thumbnails"), name);
            }

            return candidates.FirstOrDefault(File.Exists);
        }

        /// <summary>判断扩展名是否在支持列表中。</summary>
        public static bool IsSupported(string path) =>
            SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        private static void AddCandidates(List<string> candidates, string directory, string name)
        {
            foreach (var extension in ThumbnailExtensions)
                candidates.Add(Path.Combine(directory, name + extension));
        }
    }
}
