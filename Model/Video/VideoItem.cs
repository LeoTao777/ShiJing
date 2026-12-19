using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ShiJing.Model.Categories;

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
        private bool _isSelected;
        private int _snapshotCount;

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
        /// 当前是否在视频页中被选中（截图快捷键作用于选中的视频卡片）。
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// 该视频已保存的截图数量（数据来自 VideoSnapshots 表）。
        /// </summary>
        public int SnapshotCount
        {
            get => _snapshotCount;
            set => SetProperty(ref _snapshotCount, value, alsoNotify: new[] { nameof(SnapshotCountText), nameof(HasSnapshots) });
        }

        /// <summary>是否存在已保存的截图。</summary>
        public bool HasSnapshots => SnapshotCount > 0;

        /// <summary>卡片截图角标文本。</summary>
        public string SnapshotCountText => $"{SnapshotCount} 张";

        /// <summary>
        /// 标签，例如：旅行、风景。为空时卡片不显示标签行。
        /// </summary>
        public ObservableCollection<string> Tags { get; } = new();

        /// <summary>
        /// 已分配的分类。分类定义来自数据库，赋值时由外部传入对应实例。
        /// </summary>
        public ObservableCollection<VideoCategory> Categories { get; } = new();

        /// <summary>
        /// 卡片右下角显示的分类摘要：显示主要分类的完整路径（层级过深时中间省略）。
        /// 分配了多个分类时在末尾追加「+N」，完整内容见 <see cref="CategoryDetails"/>。
        /// </summary>
        public string CategorySummary
        {
            get
            {
                var ordered = OrderCategories(Categories).ToList();
                if (ordered.Count == 0)
                    return "未分类";

                var primary = ordered[0].CompactPath;
                return ordered.Count == 1 ? primary : $"{primary} +{ordered.Count - 1}";
            }
        }

        /// <summary>
        /// 卡片分类胶囊的悬浮提示：显示全部已分配分类的紧凑路径，每行一个。
        /// </summary>
        public string CategoryDetails => Categories.Count == 0
            ? "未分类"
            : string.Join("\n", OrderCategories(Categories).Select(category => category.CompactPath));

        /// <summary>
        /// 是否已分配至少一个分类。
        /// </summary>
        public bool HasCategories => Categories.Count > 0;

        /// <summary>
        /// 替换已分配的分类并刷新卡片摘要。
        /// </summary>
        public void SetCategories(IEnumerable<VideoCategory> categories)
        {
            Categories.Clear();
            foreach (var category in OrderCategories(categories
                         .GroupBy(category => category.Id)
                         .Select(group => group.First())))
            {
                Categories.Add(category);
            }

            NotifyCategoriesChanged();
        }

        /// <summary>
        /// 按分类树的前序顺序排列多个分类：直接用 SortPath，缺失时回退到层级 + 排序号。
        /// </summary>
        private static IEnumerable<VideoCategory> OrderCategories(IEnumerable<VideoCategory> categories) =>
            categories
                .OrderBy(category => string.IsNullOrEmpty(category.SortPath) ? "~" : category.SortPath,
                    StringComparer.Ordinal)
                .ThenBy(category => category.Level)
                .ThenBy(category => category.SortOrder)
                .ThenBy(category => category.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 追加一个分类（已存在时忽略）。
        /// </summary>
        public void AddCategory(VideoCategory category)
        {
            if (category is null || Categories.Any(item => item.Id == category.Id))
                return;

            Categories.Add(category);
            NotifyCategoriesChanged();
        }

        /// <summary>
        /// 移除指定主键的分类。
        /// </summary>
        public void RemoveCategory(long categoryId)
        {
            var existing = Categories.FirstOrDefault(item => item.Id == categoryId);
            if (existing is null)
                return;

            Categories.Remove(existing);
            NotifyCategoriesChanged();
        }

        /// <summary>
        /// 判断是否已分配到指定分类。
        /// </summary>
        public bool HasCategory(long categoryId) => Categories.Any(item => item.Id == categoryId);

        private void NotifyCategoriesChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Categories)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CategorySummary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CategoryDetails)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCategories)));
        }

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
