using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ShiJing.Model.Video
{
    /// <summary>
    /// 视频卡片的数据模型：承载缩略图与基本信息。
    /// 由 Services.VideoFileService 扫描 / 加载，VideoCardControl 只负责展示。
    /// 实现 INotifyPropertyChanged，便于外部（如异步补填时长、追加标签后）刷新绑定。
    /// </summary>
    public class VideoItem : INotifyPropertyChanged
    {
        private string _filePath = string.Empty;
        private string _fileName = string.Empty;
        private string _fileSize = string.Empty;
        private long _fileSizeBytes;
        private DateTime _modifiedTime;
        private TimeSpan? _duration;
        private ImageSource? _thumbnail;
        private string? _thumbnailPath;

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// 视频文件的完整路径。
        /// </summary>
        public string FilePath
        {
            get => _filePath;
            set => SetProperty(ref _filePath, value);
        }

        /// <summary>
        /// 视频文件名，例如：旅行记录.mp4。
        /// </summary>
        public string FileName
        {
            get => _fileName;
            set => SetProperty(ref _fileName, value, alsoNotify: new[] { nameof(DisplayName) });
        }

        /// <summary>
        /// 外部指定的文件大小文本（兼容旧数据）。留空时 FileSizeText 会按 FileSizeBytes 自动换算单位。
        /// </summary>
        public string FileSize
        {
            get => _fileSize;
            set => SetProperty(ref _fileSize, value, alsoNotify: new[] { nameof(FileSizeText) });
        }

        /// <summary>
        /// 文件字节数，用于自动格式化为 B / KB / MB / GB / TB。
        /// </summary>
        public long FileSizeBytes
        {
            get => _fileSizeBytes;
            set => SetProperty(ref _fileSizeBytes, value, alsoNotify: new[] { nameof(FileSizeText) });
        }

        /// <summary>
        /// 文件最后修改时间。
        /// </summary>
        public DateTime ModifiedTime
        {
            get => _modifiedTime;
            set => SetProperty(ref _modifiedTime, value, alsoNotify: new[] { nameof(DateText) });
        }

        /// <summary>
        /// 视频时长。由 ffprobe 读取；未提取到时长时为空，DurationText 显示 --:--。
        /// </summary>
        public TimeSpan? Duration
        {
            get => _duration;
            set => SetProperty(ref _duration, value, alsoNotify: new[] { nameof(DurationText) });
        }

        /// <summary>
        /// 已解码的缩略图。由调用方直接提供，控件会优先使用它。
        /// </summary>
        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set => SetProperty(ref _thumbnail, value);
        }

        /// <summary>
        /// 本地缩略图图片路径（帧截图 / 配套封面图）。控件会在后台线程解码，不阻塞 UI。
        /// </summary>
        public string? ThumbnailPath
        {
            get => _thumbnailPath;
            set => SetProperty(ref _thumbnailPath, value);
        }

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
        /// 视频时长由 VideoFileService 通过 ffprobe 另行填充。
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

        private bool SetProperty<T>(
            ref T field,
            T value,
            [CallerMemberName] string? propertyName = null,
            params string[] alsoNotify)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            foreach (var name in alsoNotify)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }
    }
}
