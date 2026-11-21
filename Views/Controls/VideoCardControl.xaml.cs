using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShiJing.Model.Video;
using ShiJing.Services;
using ShiJing.Utils.Logger;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
namespace ShiJing.Views.Controls
{
    /// <summary>
    /// 视频卡片控件（对应 UI 设计稿中的单个视频卡片）：
    /// 上半部分显示视频缩略图与时长角标，下半部分显示标题、日期、文件大小、标签和更多操作。
    ///
    /// 两种用法：
    /// 1) 绑定 Video（VideoItem）——列表场景，缩略图按 Video.ThumbnailPath 后台按需解码；
    /// 2) 只给 VideoPath ——控件自行读取文件基本信息并查找配套缩略图。
    /// </summary>
    public partial class VideoCardControl : UserControl
    {
        private static readonly Brush DefaultCardBorderBrush = CreateFrozenBrush(0xE5, 0xEA, 0xF1);
        private static readonly VideoFileService FileService = new();

        private VideoItem? _loadedVideo;
        private int _loadVersion;
        private int _thumbnailVersion;

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public VideoCardControl()
        {
            InitializeComponent();

            // 设计器里放一份示例数据，便于直接预览卡片外观（运行时不会执行）。
            if (DesignerProperties.GetIsInDesignMode(this))
            {
                var sample = new VideoItem
                {
                    FileName = "旅行记录 - 日本富士山.mp4",
                    FilePath = @"D:\Video\旅行记录 - 日本富士山.mp4",
                    FileSizeBytes = 1288490188,
                    ModifiedTime = new DateTime(2025, 10, 9),
                    Duration = new TimeSpan(2, 34, 12),
                };
                sample.Tags.Add("旅行");
                SetCurrentValue(DisplayVideoProperty, sample);
                SetCurrentValue(DisplayTagsProperty, sample.Tags);
            }
        }

        // ==================== 对外依赖属性 ====================

        /// <summary>卡片数据（缩略图 + 基本信息）。列表里直接 Video="{Binding}" 即可。</summary>
        public VideoItem? Video
        {
            get => (VideoItem?)GetValue(VideoProperty);
            set => SetValue(VideoProperty, value);
        }

        public static readonly DependencyProperty VideoProperty =
            DependencyProperty.Register(nameof(Video), typeof(VideoItem), typeof(VideoCardControl),
                new PropertyMetadata(null, OnVisualInputChanged));

        /// <summary>
        /// 只传视频文件路径：控件自动读取文件名 / 大小 / 修改时间，并查找同名缩略图。
        /// 与 Video 同时设置时以 Video 为准。
        /// </summary>
        public string? VideoPath
        {
            get => (string?)GetValue(VideoPathProperty);
            set => SetValue(VideoPathProperty, value);
        }

        public static readonly DependencyProperty VideoPathProperty =
            DependencyProperty.Register(nameof(VideoPath), typeof(string), typeof(VideoCardControl),
                new PropertyMetadata(null, OnVideoPathChanged));

        /// <summary>直接指定已解码的缩略图，优先级最高。</summary>
        public ImageSource? ThumbnailSource
        {
            get => (ImageSource?)GetValue(ThumbnailSourceProperty);
            set => SetValue(ThumbnailSourceProperty, value);
        }

        public static readonly DependencyProperty ThumbnailSourceProperty =
            DependencyProperty.Register(nameof(ThumbnailSource), typeof(ImageSource), typeof(VideoCardControl),
                new PropertyMetadata(null, OnVisualInputChanged));

        /// <summary>缩略图图片路径（优先级高于 Video.ThumbnailPath），控件在后台线程解码。</summary>
        public string? ThumbnailPath
        {
            get => (string?)GetValue(ThumbnailPathProperty);
            set => SetValue(ThumbnailPathProperty, value);
        }

        public static readonly DependencyProperty ThumbnailPathProperty =
            DependencyProperty.Register(nameof(ThumbnailPath), typeof(string), typeof(VideoCardControl),
                new PropertyMetadata(null, OnVisualInputChanged));

        /// <summary>标签（优先级高于 Video.Tags）；为 null 时使用 Video.Tags。</summary>
        public IEnumerable<string>? Tags
        {
            get => (IEnumerable<string>?)GetValue(TagsProperty);
            set => SetValue(TagsProperty, value);
        }

        public static readonly DependencyProperty TagsProperty =
            DependencyProperty.Register(nameof(Tags), typeof(IEnumerable<string>), typeof(VideoCardControl),
                new PropertyMetadata(null, OnVisualInputChanged));

        /// <summary>缩略图区域高度，默认 180；列表布局可改成 136 之类以贴近 16:9。</summary>
        public double ThumbnailHeight
        {
            get => (double)GetValue(ThumbnailHeightProperty);
            set => SetValue(ThumbnailHeightProperty, value);
        }

        public static readonly DependencyProperty ThumbnailHeightProperty =
            DependencyProperty.Register(nameof(ThumbnailHeight), typeof(double), typeof(VideoCardControl),
                new PropertyMetadata(180.0));

        /// <summary>缩略图解码宽度（像素），限制内存占用，默认 480。</summary>
        public int ThumbnailDecodeWidth
        {
            get => (int)GetValue(ThumbnailDecodeWidthProperty);
            set => SetValue(ThumbnailDecodeWidthProperty, value);
        }

        public static readonly DependencyProperty ThumbnailDecodeWidthProperty =
            DependencyProperty.Register(nameof(ThumbnailDecodeWidth), typeof(int), typeof(VideoCardControl),
                new PropertyMetadata(VideoFileService.DefaultThumbnailDecodeWidth));

        /// <summary>卡片背景，可绑定主题画刷。</summary>
        public Brush CardBackground
        {
            get => (Brush)GetValue(CardBackgroundProperty);
            set => SetValue(CardBackgroundProperty, value);
        }

        public static readonly DependencyProperty CardBackgroundProperty =
            DependencyProperty.Register(nameof(CardBackground), typeof(Brush), typeof(VideoCardControl),
                new PropertyMetadata(Brushes.White));

        /// <summary>卡片边框画刷，可绑定主题画刷。</summary>
        public Brush CardBorderBrush
        {
            get => (Brush)GetValue(CardBorderBrushProperty);
            set => SetValue(CardBorderBrushProperty, value);
        }

        public static readonly DependencyProperty CardBorderBrushProperty =
            DependencyProperty.Register(nameof(CardBorderBrush), typeof(Brush), typeof(VideoCardControl),
                new PropertyMetadata(DefaultCardBorderBrush));

        /// <summary>菜单「打开文件位置」命令；参数为 VideoItem。未设置时用资源管理器选中文件。</summary>
        public ICommand? OpenFolderCommand
        {
            get => (ICommand?)GetValue(OpenFolderCommandProperty);
            set => SetValue(OpenFolderCommandProperty, value);
        }

        public static readonly DependencyProperty OpenFolderCommandProperty =
            DependencyProperty.Register(nameof(OpenFolderCommand), typeof(ICommand), typeof(VideoCardControl),
                new PropertyMetadata(null));

        /// <summary>菜单「删除记录」命令；参数为 VideoItem。</summary>
        public ICommand? RemoveCommand
        {
            get => (ICommand?)GetValue(RemoveCommandProperty);
            set => SetValue(RemoveCommandProperty, value);
        }

        public static readonly DependencyProperty RemoveCommandProperty =
            DependencyProperty.Register(nameof(RemoveCommand), typeof(ICommand), typeof(VideoCardControl),
                new PropertyMetadata(null));

        /// <summary>菜单「打开视频」/ 双击缩略图命令；参数为 VideoItem。未设置时用系统默认程序打开。</summary>
        public ICommand? OpenVideoCommand
        {
            get => (ICommand?)GetValue(OpenVideoCommandProperty);
            set => SetValue(OpenVideoCommandProperty, value);
        }

        public static readonly DependencyProperty OpenVideoCommandProperty =
            DependencyProperty.Register(nameof(OpenVideoCommand), typeof(ICommand), typeof(VideoCardControl),
                new PropertyMetadata(null));

        // ==================== 内部展示用属性（XAML 绑定目标） ====================

        /// <summary>实际展示的数据项，通常由 Video 或 VideoPath 计算得到，外部无需设置。</summary>
        public VideoItem? DisplayVideo
        {
            get => (VideoItem?)GetValue(DisplayVideoProperty);
            set => SetValue(DisplayVideoProperty, value);
        }

        public static readonly DependencyProperty DisplayVideoProperty =
            DependencyProperty.Register(nameof(DisplayVideo), typeof(VideoItem), typeof(VideoCardControl),
                new PropertyMetadata(null));

        /// <summary>实际展示的缩略图，通常由 ThumbnailSource / ThumbnailPath / Video.Thumbnail 计算得到。</summary>
        public ImageSource? DisplayThumbnail
        {
            get => (ImageSource?)GetValue(DisplayThumbnailProperty);
            set => SetValue(DisplayThumbnailProperty, value);
        }

        public static readonly DependencyProperty DisplayThumbnailProperty =
            DependencyProperty.Register(nameof(DisplayThumbnail), typeof(ImageSource), typeof(VideoCardControl),
                new PropertyMetadata(null));

        /// <summary>实际展示的标签集合。</summary>
        public IEnumerable<string>? DisplayTags
        {
            get => (IEnumerable<string>?)GetValue(DisplayTagsProperty);
            set => SetValue(DisplayTagsProperty, value);
        }

        public static readonly DependencyProperty DisplayTagsProperty =
            DependencyProperty.Register(nameof(DisplayTags), typeof(IEnumerable<string>), typeof(VideoCardControl),
                new PropertyMetadata(null));

        // ==================== 数据与缩略图加载 ====================

        private static void OnVisualInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var card = (VideoCardControl)d;
            card.RefreshDisplayVideo();
            card.RefreshTags();
            card.RefreshThumbnail();
        }

        private static void OnVideoPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((VideoCardControl)d).LoadVideoAsync(e.NewValue as string);

        /// <summary>外部修改了 VideoItem 的属性后，调用此方法刷新卡片。</summary>
        public void Refresh()
        {
            RefreshDisplayVideo();
            RefreshTags();
            RefreshThumbnail();
        }

        private void RefreshDisplayVideo() =>
            SetCurrentValue(DisplayVideoProperty, Video ?? _loadedVideo);

        private void RefreshTags()
        {
            IEnumerable<string>? tags = Tags ?? DisplayVideo?.Tags;
            SetCurrentValue(DisplayTagsProperty, tags);
        }

        private async void LoadVideoAsync(string? path)
        {
            var version = ++_loadVersion;

            if (string.IsNullOrWhiteSpace(path))
            {
                _loadedVideo = null;
                Refresh();
                return;
            }

            try
            {
                var item = await FileService.LoadAsync(path!, ThumbnailPath).ConfigureAwait(true);
                if (version != _loadVersion)
                    return;
                _loadedVideo = item;
            }
            catch (Exception ex)
            {
                // 路径异常时不再调用 FromFile（可能二次抛错），只保留文件名展示占位卡片。
                _loadedVideo = new VideoItem
                {
                    FilePath = path!,
                    FileName = Path.GetFileName(path!),
                };
                AppLogger.Warning($"读取视频信息失败：{path}，{ex.Message}");
            }

            if (version != _loadVersion)
                return;
            Refresh();
        }

        private void RefreshThumbnail()
        {
            var version = ++_thumbnailVersion;

            // 1) 直接给定的 ImageSource
            if (ThumbnailSource is ImageSource direct)
            {
                SetCurrentValue(DisplayThumbnailProperty, direct);
                return;
            }

            var video = DisplayVideo;

            // 2) 数据项里已经解码好的图
            if (video?.Thumbnail is ImageSource decoded)
            {
                SetCurrentValue(DisplayThumbnailProperty, decoded);
                return;
            }

            // 3) 本地图片路径：后台解码，版本号避免快速切换时旧图覆盖新图
            var path = ThumbnailPath;
            if (string.IsNullOrWhiteSpace(path))
                path = video?.ThumbnailPath;

            SetCurrentValue(DisplayThumbnailProperty, null);
            if (!string.IsNullOrWhiteSpace(path))
                _ = LoadThumbnailAsync(path!, version);
        }

        private async Task LoadThumbnailAsync(string path, int version)
        {
            try
            {
                var image = await VideoFileService.LoadThumbnailAsync(path, ThumbnailDecodeWidth).ConfigureAwait(true);
                if (version != _thumbnailVersion)
                    return;
                SetCurrentValue(DisplayThumbnailProperty, image);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"缩略图加载失败：{path}，{ex.Message}");
            }
        }

        // ==================== 内部交互（code-behind 处理，不建内部 ViewModel） ====================

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.ContextMenu is ContextMenu menu)
            {
                menu.PlacementTarget = button;
                menu.IsOpen = true;
            }
        }

        private void Thumbnail_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
                OpenVideo(DisplayVideo);
        }

        private void OpenVideoMenuItem_Click(object sender, RoutedEventArgs e) => OpenVideo(DisplayVideo);

        private void OpenVideo(VideoItem? item)
        {
            if (item is null)
                return;

            if (OpenVideoCommand?.CanExecute(item) == true)
            {
                OpenVideoCommand.Execute(item);
                return;
            }

            Launch(item.FilePath);
        }

        private void OpenFolderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var item = DisplayVideo;
            if (item is null)
                return;

            if (OpenFolderCommand?.CanExecute(item) == true)
            {
                OpenFolderCommand.Execute(item);
                return;
            }

            if (File.Exists(item.FilePath))
                Launch("explorer.exe", $"/select,\"{item.FilePath}\"");
        }

        private void RemoveMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var item = DisplayVideo;
            if (item is not null && RemoveCommand?.CanExecute(item) == true)
                RemoveCommand.Execute(item);
        }

        private static void Launch(string fileName, string? arguments = null)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return;

            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments ?? string.Empty)
                {
                    UseShellExecute = true,
                };
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"打开失败：{fileName}，{ex.Message}");
            }
        }
    }
}
