using System;
using System.Windows.Media;
using Prism.Mvvm;

namespace ShiJing.Model.Video
{
    /// <summary>
    /// 视频截图（用户在视频某一时间点抓取的画面），一个视频可以有多张。
    /// 由 SnapshotService 从 ffmpeg 抓帧并写入 SQLite 的 <c>VideoSnapshots</c> 表。
    /// 其中任意一张可以通过 VideoThumbnailService 绑定为视频卡片封面。
    /// </summary>
    public class VideoSnapshot : BindableBase
    {
        private bool _isBound;
        private ImageSource? _preview;

        /// <summary>数据库主键。</summary>
        public long Id { get; set; }

        /// <summary>来源视频完整路径。</summary>
        public string VideoPath { get; set; } = string.Empty;

        /// <summary>截图文件完整路径。</summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>截取时间点（毫秒）。</summary>
        public long PositionMs { get; set; }

        /// <summary>图片宽度（像素），未读取时为 0。</summary>
        public int Width { get; set; }

        /// <summary>图片高度（像素），未读取时为 0。</summary>
        public int Height { get; set; }

        /// <summary>来源类型：frame = 从视频抓帧；import = 外部图片。</summary>
        public string Source { get; set; } = "frame";

        /// <summary>创建时间。</summary>
        public DateTimeOffset CreatedAt { get; set; }

        /// <summary>截取时间点。</summary>
        public TimeSpan Position => TimeSpan.FromMilliseconds(PositionMs);

        /// <summary>截取时间点文本：屏幕截图固定显示「截图」，视频抓帧显示时间点。</summary>
        public string PositionText => string.Equals(Source, "screen", StringComparison.OrdinalIgnoreCase)
            ? "截图"
            : FormatPosition(Position);

        /// <summary>是否是外部导入的图片（而非视频抓帧）。</summary>
        public bool IsExternal => string.Equals(Source, "import", StringComparison.OrdinalIgnoreCase);

        /// <summary>当前是否被绑定为视频的卡片缩略图（列表展示用，仅内存状态）。</summary>
        public bool IsBound
        {
            get => _isBound;
            set => SetProperty(ref _isBound, value);
        }

        /// <summary>列表展示用的预览图（后台解码并冻结，仅内存状态）。</summary>
        public ImageSource? Preview
        {
            get => _preview;
            set => SetProperty(ref _preview, value);
        }

        /// <summary>格式化时间点：1 小时内显示 mm:ss，超过 1 小时显示 h:mm:ss。</summary>
        public static string FormatPosition(TimeSpan position)
        {
            if (position < TimeSpan.Zero)
                position = TimeSpan.Zero;

            return position.TotalHours >= 1
                ? position.ToString(@"h\:mm\:ss")
                : position.ToString(@"mm\:ss");
        }
    }
}
