using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ShiJing.Model.Settings;
using ShiJing.Model.Video;
using ShiJing.Services.Hotkeys;
using ShiJing.Services.Thumbnails;
using ShiJing.Utils.Logger;
using ShiJing.Utils.Settings;
using JpegEncoder = System.Drawing.Imaging.Encoder;

namespace ShiJing.Services.Snapshots
{
    /// <summary>
    /// 视频截图业务入口（单例）：
    /// - 用屏幕框选截图（<see cref="ScreenCaptureService"/>，底层为 ScreenGrab 包，参考 STranslate 实现）
    ///   抓取用户框选的屏幕区域，落盘到设置的截图目录，并写入 SQLite 的 VideoSnapshots 表；
    /// - 一个视频可保存多张截图，任意一张可经 <see cref="BindSnapshot"/> 绑定为卡片缩略图
    ///   （底层复用 VideoThumbnails 表与 VideoThumbnailService）；
    /// - 负责按设置注册全局截图快捷键（<see cref="TryApplyHotkey"/>）。
    /// 每次读取都直接查询数据库，不做进程内缓存。
    /// </summary>
    public sealed class SnapshotService
    {
        /// <summary>屏幕截图保存为 JPEG 时的质量（0~100）。</summary>
        private const long JpegQuality = 90;

        private readonly SnapshotRepository _repository = new();

        private SnapshotService()
        {
        }

        public static SnapshotService Instance { get; } = new();

        /// <summary>某个视频的截图列表发生变化（新增 / 删除）。</summary>
        public event EventHandler<SnapshotsChangedEventArgs>? SnapshotsChanged;

        /// <summary>SQLite 数据库文件路径。</summary>
        public string DatabasePath => _repository.DatabasePath;

        /// <summary>应用启动时调用一次，创建截图表。</summary>
        public void Initialize() => _repository.EnsureCreated();

        /// <summary>读取截图根目录（来自 settings.json 的截图设置）。</summary>
        public string GetSnapshotRootDirectory()
        {
            var settings = LoadSnapshotSettings();
            return !string.IsNullOrWhiteSpace(settings.SnapShotDirectory)
                ? settings.SnapShotDirectory
                : Path.Combine(AppContext.BaseDirectory, "snapshots");
        }

        /// <summary>
        /// 屏幕框选截图：弹出选区遮罩，用户框选区域后保存为 JPEG 并写入数据库。
        /// 用户取消（Esc / 右键）返回 null；必须在 UI 线程调用。
        /// </summary>
        public async Task<VideoSnapshot?> CaptureScreenAsync(
            string videoPath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                throw new InvalidOperationException("视频路径不能为空。");

            var settings = LoadSnapshotSettings();
            using var bitmap = await ScreenCaptureService
                .Instance
                .CaptureAsync(settings.ShowAuxiliaryLines);
            if (bitmap is null)
                return null;

            cancellationToken.ThrowIfCancellationRequested();

            var directory = GetVideoSnapshotDirectory(videoPath);
            Directory.CreateDirectory(directory);
            var filePath = CreateSnapshotFilePath(directory);

            // 编解码交给后台线程，不阻塞 UI。
            await Task.Run(() => SaveBitmapAsJpeg(bitmap, filePath), cancellationToken)
                .ConfigureAwait(false);

            var snapshot = new VideoSnapshot
            {
                VideoPath = videoPath,
                FilePath = Path.GetFullPath(filePath),
                PositionMs = 0,
                Width = bitmap.Width,
                Height = bitmap.Height,
                Source = "screen",
                CreatedAt = DateTimeOffset.Now,
            };
            snapshot.Id = _repository.Add(snapshot);

            SnapshotsChanged?.Invoke(this, new SnapshotsChangedEventArgs(videoPath, snapshot));
            return snapshot;
        }

        /// <summary>读取一个视频的全部截图（按时间点升序）。</summary>
        public IReadOnlyList<VideoSnapshot> GetSnapshots(string videoPath) =>
            _repository.GetByVideo(videoPath);

        /// <summary>读取一个视频的截图数量。</summary>
        public int GetSnapshotCount(string videoPath) => _repository.GetCount(videoPath);

        /// <summary>批量读取视频截图数量，返回「视频路径 → 数量」。</summary>
        public IReadOnlyDictionary<string, int> GetSnapshotCounts(IEnumerable<string> videoPaths) =>
            _repository.GetCounts(videoPaths);

        /// <summary>把某张截图绑定为视频的卡片缩略图（复用 VideoThumbnailService）。</summary>
        public void BindSnapshot(VideoSnapshot snapshot)
        {
            if (snapshot is null)
                return;

            VideoThumbnailService.Instance.BindThumbnail(snapshot.VideoPath, snapshot.FilePath);
        }

        /// <summary>
        /// 删除一张截图：删数据库记录与磁盘文件；若它正是当前绑定的缩略图则恢复默认缩略图。
        /// 返回是否同时清除了缩略图绑定。
        /// </summary>
        public bool DeleteSnapshot(VideoSnapshot snapshot)
        {
            if (snapshot is null)
                return false;

            var wasBound = false;
            try
            {
                var bound = VideoThumbnailService.Instance.GetThumbnailPath(snapshot.VideoPath);
                wasBound = !string.IsNullOrWhiteSpace(bound)
                    && string.Equals(bound, snapshot.FilePath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取缩略图绑定失败：{snapshot.VideoPath}，{ex.Message}");
            }

            _repository.Delete(snapshot.Id);

            try
            {
                if (File.Exists(snapshot.FilePath))
                    File.Delete(snapshot.FilePath);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"删除截图文件失败：{snapshot.FilePath}，{ex.Message}");
            }

            if (wasBound)
            {
                try
                {
                    VideoThumbnailService.Instance.ClearThumbnail(snapshot.VideoPath);
                }
                catch (Exception ex)
                {
                    AppLogger.Warning($"清除缩略图绑定失败：{snapshot.VideoPath}，{ex.Message}");
                }
            }

            SnapshotsChanged?.Invoke(this, new SnapshotsChangedEventArgs(snapshot.VideoPath, null));
            return wasBound;
        }

        /// <summary>
        /// 按设置中的快捷键文本注册（或清除）全局截图快捷键。
        /// 文本为空表示不启用快捷键；注册失败时通过 <paramref name="error"/> 返回原因。
        /// </summary>
        public bool TryApplyHotkey(string? hotkeyText, out string? error)
        {
            if (string.IsNullOrWhiteSpace(hotkeyText))
            {
                GlobalHotkeyService.Instance.Unregister();
                error = null;
                return true;
            }

            if (!HotkeyGesture.TryParse(hotkeyText, out var gesture))
            {
                error = $"快捷键格式无效：{hotkeyText}";
                return false;
            }

            return GlobalHotkeyService.Instance.TryRegister(gesture, out error);
        }

        /// <summary>读取设置中的截图子项；配置不可用时回退默认值。</summary>
        private static SnapShotSettingModel LoadSnapshotSettings()
        {
            try
            {
                return SettingsManager.LoadOrCreate().SnapShot;
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"读取截图设置失败：{ex.Message}");
                return new SnapShotSettingModel();
            }
        }

        /// <summary>
        /// 截图目录下的视频子目录：<c>&lt;根目录&gt;\&lt;视频名&gt;_&lt;路径Hash8&gt;</c>，
        /// 按视频完整路径哈希区分不同目录下的同名视频。
        /// </summary>
        private string GetVideoSnapshotDirectory(string videoPath)
        {
            var root = GetSnapshotRootDirectory();
            var name = Path.GetFileNameWithoutExtension(videoPath);
            foreach (var invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            if (string.IsNullOrWhiteSpace(name))
                name = "video";

            var fullPath = Path.GetFullPath(videoPath).ToUpperInvariant();
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(fullPath)))[..8];
            return Path.Combine(root, $"{name}_{hash}");
        }

        /// <summary>生成不重复的截图文件名（毫秒时间戳，重名时追加序号）。</summary>
        private static string CreateSnapshotFilePath(string directory)
        {
            var baseName = $"shot_{DateTime.Now:yyyyMMdd-HHmmss-fff}";
            var path = Path.Combine(directory, baseName + ".jpg");
            var index = 1;
            while (File.Exists(path))
                path = Path.Combine(directory, $"{baseName}_{index++}.jpg");
            return path;
        }

        /// <summary>把位图按 JPEG（质量 90）保存到指定路径。</summary>
        private static void SaveBitmapAsJpeg(Bitmap bitmap, string filePath)
        {
            var codec = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid);
            if (codec is null)
            {
                bitmap.Save(filePath, ImageFormat.Jpeg);
                return;
            }

            using var parameters = new EncoderParameters(1);
            using var quality = new EncoderParameter(JpegEncoder.Quality, JpegQuality);
            parameters.Param[0] = quality;
            bitmap.Save(filePath, codec, parameters);
        }
    }

    /// <summary>视频截图列表变化的事件参数。</summary>
    public sealed class SnapshotsChangedEventArgs : EventArgs
    {
        public SnapshotsChangedEventArgs(string videoPath, VideoSnapshot? snapshot)
        {
            VideoPath = videoPath;
            Snapshot = snapshot;
        }

        /// <summary>截图所属的视频文件路径。</summary>
        public string VideoPath { get; }

        /// <summary>新增的截图；删除时为 null。</summary>
        public VideoSnapshot? Snapshot { get; }
    }
}
