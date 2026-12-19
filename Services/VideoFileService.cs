using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShiJing.Model.Video;
using ShiJing.Services.Snapshots;
using ShiJing.Services.Thumbnails;
using ShiJing.Utils.Logger;

namespace ShiJing.Services
{
    /// <summary>
    /// 视频文件服务：扫描文件夹、读取视频基本信息与时长、在后台线程加载 / 解码缩略图。
    /// 时长通过随应用分发的 ffprobe.exe 读取（见 FFprobeService）；未部署或读取失败时保持 --:--。
    /// 缩略图解析顺序：用户绑定的关键截图（VideoThumbnailService）→ 配套封面图（FindThumbnailPath）；
    /// 两者都没有时 VideoCardControl 会回退到 Windows 资源管理器生成的系统缩略图。
    /// 从视频流抓帧需要额外接入 FFmpeg / MediaFoundation，抓取后把图片路径写入
    /// VideoItem.ThumbnailPath 或绑定到 VideoThumbnailService 即可，本服务的其余部分无需改动。
    /// </summary>
    public class VideoFileService
    {
        /// <summary>批量读取时长时的最大并发 ffprobe 进程数，避免一次拉起几百个进程。</summary>
        private const int DurationProbeConcurrency = 4;

        private readonly FFprobeService _ffprobe = new();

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
        /// 扫描文件夹，按修改时间倒序返回视频项：读取文件基本信息 + ffprobe 时长 + 缩略图路径。
        /// 时长在返回给 UI 之前已填好（不需要事后异步回填），图片解码交给 VideoCardControl 按需在后台完成。
        /// </summary>
        public async Task<IReadOnlyList<VideoItem>> ScanFolderAsync(
            string folder,
            bool includeSubdirectories = false,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return Array.Empty<VideoItem>();

            var items = await Task.Run(() =>
            {
                var result = new List<VideoItem>();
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
                        result.Add(item);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warning($"扫描视频文件夹中断：{folder}，{ex.Message}");
                }

                return (IReadOnlyList<VideoItem>)result;
            }, cancellationToken).ConfigureAwait(false);

            // 用户选择的关键截图优先于扫描时找到的配套封面图。
            ApplyBoundThumbnails(items);

            // 截图数量（卡片角标 / 多缩略图列表入口）。
            ApplySnapshotCounts(items);

            // 时长读取放在文件枚举之后：限流并发调用 ffprobe，单个文件失败不影响其它项。
            await FillDurationsAsync(items, cancellationToken).ConfigureAwait(false);

            return items
                .OrderByDescending(item => item.ModifiedTime)
                .ToList();
        }

        /// <summary>
        /// 限流并发调用 ffprobe 补齐时长；只记一条汇总日志，避免每个文件刷屏。
        /// ffprobe 未部署时直接跳过，Duration 保持 null（卡片显示 --:--）。
        /// </summary>
        private async Task FillDurationsAsync(
            IReadOnlyList<VideoItem> items,
            CancellationToken cancellationToken)
        {
            if (items.Count == 0 || !_ffprobe.IsAvailable)
                return;

            using var semaphore = new SemaphoreSlim(DurationProbeConcurrency);
            var tasks = items.Select(async item =>
            {
                await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    item.Duration = await _ffprobe
                        .ReadDurationAsync(item.FilePath, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);

            var readCount = items.Count(item => item.Duration.HasValue);
            if (readCount == items.Count)
                AppLogger.Info($"已读取 {readCount} 个视频的时长");
            else
                AppLogger.Warning($"视频时长读取：成功 {readCount}/{items.Count}，未取到的显示 --:--");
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
            item.Duration = await _ffprobe
                .ReadDurationAsync(filePath, cancellationToken)
                .ConfigureAwait(false);

            var path = thumbnailPath;
            if (string.IsNullOrWhiteSpace(path))
                path = ResolveBoundThumbnailPath(filePath);
            if (string.IsNullOrWhiteSpace(path))
                path = FindThumbnailPath(item);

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
        /// 把用户绑定的缩略图套用到扫描结果上（已绑定的路径覆盖配套封面图）。
        /// 数据库异常时只记录日志，不影响文件夹扫描。
        /// </summary>
        private static void ApplyBoundThumbnails(IReadOnlyList<VideoItem> items)
        {
            if (items.Count == 0)
                return;

            try
            {
                var bound = VideoThumbnailService.Instance.GetAssignments(
                    items.Select(item => item.FilePath));

                foreach (var item in items)
                {
                    if (bound.TryGetValue(item.FilePath, out var path) && !string.IsNullOrWhiteSpace(path))
                        item.ThumbnailPath = path;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取视频缩略图绑定失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 批量读取每个视频的截图数量并填到 <see cref="VideoItem.SnapshotCount" />。
        /// 数据库异常时只记录日志，不影响文件夹扫描。
        /// </summary>
        private static void ApplySnapshotCounts(IReadOnlyList<VideoItem> items)
        {
            if (items.Count == 0)
                return;

            try
            {
                var counts = SnapshotService.Instance.GetSnapshotCounts(
                    items.Select(item => item.FilePath));

                foreach (var item in items)
                {
                    if (counts.TryGetValue(item.FilePath, out var count))
                        item.SnapshotCount = count;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取视频截图数量失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 读取用户为视频绑定的缩略图路径；未绑定或数据库不可用时返回 null。
        /// </summary>
        private static string? ResolveBoundThumbnailPath(string videoPath)
        {
            try
            {
                return VideoThumbnailService.Instance.GetThumbnailPath(videoPath);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取视频缩略图绑定失败：{videoPath}，{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 配套封面图查找顺序：ThumbnailDirectory → 视频同目录 → 同目录 thumbnails 子目录，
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
