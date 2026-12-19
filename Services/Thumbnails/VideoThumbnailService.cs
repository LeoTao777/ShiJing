using System;
using System.Collections.Generic;
using System.IO;

namespace ShiJing.Services.Thumbnails
{
    /// <summary>
    /// 视频缩略图绑定业务入口（单例）。
    ///
    /// 设计约定：视频支持绑定一张用户选择的关键截图作为缩略图；
    /// 没有绑定时，卡片沿用配套封面图，再回退到 Windows 资源管理器生成的系统缩略图。
    /// 绑定关系持久化在 SQLite（<c>VideoThumbnails</c> 表），每次读取都直接查询数据库，不做进程内缓存。
    /// </summary>
    public sealed class VideoThumbnailService
    {
        private readonly ThumbnailRepository _repository = new();

        private VideoThumbnailService()
        {
        }

        public static VideoThumbnailService Instance { get; } = new();

        /// <summary>某个视频的缩略图绑定发生变化（选择 / 恢复默认）。</summary>
        public event EventHandler<VideoThumbnailChangedEventArgs>? ThumbnailChanged;

        /// <summary>SQLite 数据库文件路径。</summary>
        public string DatabasePath => _repository.DatabasePath;

        /// <summary>应用启动时调用一次，创建缩略图绑定表。</summary>
        public void Initialize() => _repository.EnsureCreated();

        /// <summary>读取单个视频绑定的缩略图路径；未绑定时返回 null。</summary>
        public string? GetThumbnailPath(string videoPath) => _repository.GetThumbnailPath(videoPath);

        /// <summary>批量读取视频缩略图绑定，返回「视频路径 → 缩略图路径」。</summary>
        public IReadOnlyDictionary<string, string> GetAssignments(IEnumerable<string> videoPaths) =>
            _repository.GetAssignments(videoPaths);

        /// <summary>
        /// 把图片绑定为视频的缩略图（用户选择的关键截图）。
        /// 图片文件不存在时抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        public void BindThumbnail(string videoPath, string thumbnailPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                throw new InvalidOperationException("视频路径不能为空。");
            if (string.IsNullOrWhiteSpace(thumbnailPath))
                throw new InvalidOperationException("缩略图路径不能为空。");

            var normalizedPath = Path.GetFullPath(thumbnailPath);
            if (!File.Exists(normalizedPath))
                throw new InvalidOperationException("选择的缩略图文件已不存在。");

            _repository.SetThumbnailPath(videoPath, normalizedPath);
            ThumbnailChanged?.Invoke(
                this,
                new VideoThumbnailChangedEventArgs(videoPath, normalizedPath));
        }

        /// <summary>
        /// 取消用户绑定的缩略图，恢复为默认缩略图（配套封面图 / 系统缩略图）。
        /// </summary>
        public void ClearThumbnail(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return;

            if (!_repository.RemoveThumbnailPath(videoPath))
                return;

            ThumbnailChanged?.Invoke(
                this,
                new VideoThumbnailChangedEventArgs(videoPath, null));
        }
    }

    /// <summary>视频缩略图绑定变化的事件参数。</summary>
    public sealed class VideoThumbnailChangedEventArgs : EventArgs
    {
        public VideoThumbnailChangedEventArgs(string videoPath, string? thumbnailPath)
        {
            VideoPath = videoPath;
            ThumbnailPath = thumbnailPath;
        }

        /// <summary>视频文件路径。</summary>
        public string VideoPath { get; }

        /// <summary>新的缩略图路径；为 null 表示已恢复默认缩略图。</summary>
        public string? ThumbnailPath { get; }
    }
}
