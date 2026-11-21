using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;

namespace ShiJing.Model.Video
{
    /// <summary>
    /// 视频卡片的数据模型：承载缩略图与基本信息。
    /// 由 Services.VideoFileService 扫描 / 加载，VideoCardControl 只负责展示。
    /// </summary>
    public class VideoItem
    {
        /// <summary>
        /// 视频文件的完整路径。
        /// </summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>
        /// 视频文件名，例如：旅行记录.mp4。
        /// </summary>
        public string FileName { get; set; } = string.Empty;

        /// <summary>
        /// 外部指定的文件大小文本（兼容旧数据）。留空时 FileSizeText 会按 FileSizeBytes 自动换算单位。
        /// </summary>
        public string FileSize { get; set; } = string.Empty;

        /// <summary>
        /// 文件字节数，用于自动格式化为 B / KB / MB / GB / TB。
        /// </summary>
        public long FileSizeBytes { get; set; }

        /// <summary>
        /// 文件最后修改时间。
        /// </summary>
        public DateTime ModifiedTime { get; set; }

        /// <summary>
        /// 视频时长。未提取到时长时为空。
        /// </summary>
        public TimeSpan? Duration { get; set; }

        /// <summary>
        /// 已解码的缩略图。由调用方直接提供，控件会优先使用它。
        /// </summary>
        public ImageSource? Thumbnail { get; set; }

        /// <summary>
        /// 本地缩略图图片路径（帧截图 / 配套封面图）。控件会在后台线程解码，不阻塞 UI。
        /// </summary>
        public string? ThumbnailPath { get; set; }

        /// <summary>
        /// 标签，例如：旅行、风景。为空时卡片不显示标签行。
        /// </summary>
        public ObservableCollection<string> Tags { get; } = new();

        /// <summary>
        /// 卡片标题：文件名去掉扩展名。
        /// </summary>
        public string DisplayName => Path.GetFileNameWithoutExtension(FileName);

        /// <summary>
        /// 日期文本（yyyy-MM-dd）。
        /// </summary>
        public string DateText => ModifiedTime == default ? "--" : ModifiedTime.ToString("yyyy-MM-dd");

        /// <summary>
        /// 文件大小显示文本。
        /// </summary>
        public string FileSizeText => string.IsNullOrWhiteSpace(FileSize) ? FormatFileSize(FileSizeBytes) : FileSize;

        /// <summary>
        /// 格式化后的视频时长。
        /// </summary>
        public string DurationText
        {
            get
            {
                if (Duration == null)
                    return "--:--";

                var duration = Duration.Value;

                return duration.TotalHours >= 1
                    ? duration.ToString(@"h\:mm\:ss")
                    : duration.ToString(@"mm\:ss");
            }
        }

        /// <summary>
        /// 按 1024 进制自动选择 B / KB / MB / GB / TB。
        /// </summary>
        public static string FormatFileSize(long bytes)
        {
            if (bytes <= 0)
                return "0 B";

            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int index = 0;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }

            return index == 0
                ? $"{bytes} B"
                : $"{value:0.#} {units[index]}";
        }

        /// <summary>
        /// 从文件路径读取基本信息（名称、大小、修改时间），不读取视频流。
        /// </summary>
        public static VideoItem FromFile(string path)
        {
            var file = new FileInfo(path);
            return new VideoItem
            {
                FilePath = file.FullName,
                FileName = file.Name,
                FileSizeBytes = file.Exists ? file.Length : 0,
                ModifiedTime = file.Exists ? file.LastWriteTime : default,
            };
        }
    }
}
