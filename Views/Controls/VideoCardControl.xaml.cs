using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ShiJing.Model.Categories;
using ShiJing.Model.Video;
using ShiJing.Services;
using ShiJing.Services.Thumbnails;
using ShiJing.Utils.Logger;
using ShiJing.Views.Windows;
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
        private INotifyCollectionChanged? _categoryOptionsSource;
        private VideoItem? _observedVideo;
        private VideoSnapshotsWindow? _snapshotWindow;

        // 缩略图解码结果缓存：RefreshThumbnail 会在多种输入变化时重复调用，
        // 缓存按来源路径命中，避免反复解码图片或反复向系统索取同一张缩略图。
        private string? _decodedThumbnailPath;
        private ImageSource? _decodedThumbnail;
        private string? _shellThumbnailFilePath;
        private ImageSource? _shellThumbnail;

        /// <summary>分类分配浮层的数据源：分类定义 + 当前视频是否已分配。</summary>
        public ObservableCollection<CategoryPickOption> CategoryPickOptions { get; } = new();

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public VideoCardControl()
        {
            InitializeComponent();

            // 浮层内容不在主视觉树中，直接绑定集合实例，避免 Popup 内的 ElementName 绑定失效。
            CategoryOptionsList.ItemsSource = CategoryPickOptions;

            // 卡片被移出可视树时解除对“分类集合”的订阅，避免长期持有已删除的卡片。
            Loaded += VideoCard_Loaded;
            Unloaded += VideoCard_Unloaded;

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

        /// <summary>单击卡片命令（选中视频，截图快捷键作用于选中的卡片）；参数为 VideoItem。</summary>
        public ICommand? SelectCommand
        {
            get => (ICommand?)GetValue(SelectCommandProperty);
            set => SetValue(SelectCommandProperty, value);
        }

        public static readonly DependencyProperty SelectCommandProperty =
            DependencyProperty.Register(nameof(SelectCommand), typeof(ICommand), typeof(VideoCardControl),
                new PropertyMetadata(null));

        /// <summary>
        /// 可分配的全部分类（来自视频页 ViewModel 的 Categories 集合）。
        /// 集合变化时卡片会自动刷新分类浮层。
        /// </summary>
        public IEnumerable<VideoCategory>? CategoryOptions
        {
            get => (IEnumerable<VideoCategory>?)GetValue(CategoryOptionsProperty);
            set => SetValue(CategoryOptionsProperty, value);
        }

        public static readonly DependencyProperty CategoryOptionsProperty =
            DependencyProperty.Register(nameof(CategoryOptions), typeof(IEnumerable<VideoCategory>),
                typeof(VideoCardControl), new PropertyMetadata(null, OnCategoryOptionsChanged));

        /// <summary>
        /// 分配 / 取消分配分类命令；参数为 <see cref="CategoryAssignmentRequest"/>。
        /// </summary>
        public ICommand? ToggleCategoryCommand
        {
            get => (ICommand?)GetValue(ToggleCategoryCommandProperty);
            set => SetValue(ToggleCategoryCommandProperty, value);
        }

        public static readonly DependencyProperty ToggleCategoryCommandProperty =
            DependencyProperty.Register(nameof(ToggleCategoryCommand), typeof(ICommand),
                typeof(VideoCardControl), new PropertyMetadata(null));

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
            card.RefreshCategoryOptions();
        }

        private static void OnCategoryOptionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var card = (VideoCardControl)d;
            card.DetachCategoryOptions();
            if (card.IsLoaded)
                card.AttachCategoryOptions(e.NewValue);

            card.RefreshCategoryOptions();
        }

        private void VideoCard_Loaded(object sender, RoutedEventArgs e)
        {
            AttachCategoryOptions(CategoryOptions);
            RefreshCategoryOptions();
            ObserveVideo(DisplayVideo);
        }

        private void VideoCard_Unloaded(object sender, RoutedEventArgs e)
        {
            DetachCategoryOptions();
            ObserveVideo(null);
        }

        /// <summary>
        /// 订阅当前展示的 VideoItem 的属性变更：外部（如全局截图快捷键）修改缩略图路径时自动刷新封面。
        /// </summary>
        private void ObserveVideo(VideoItem? video)
        {
            if (ReferenceEquals(_observedVideo, video))
                return;

            if (_observedVideo is not null)
                _observedVideo.PropertyChanged -= OnObservedVideoPropertyChanged;

            _observedVideo = video;

            if (_observedVideo is not null)
                _observedVideo.PropertyChanged += OnObservedVideoPropertyChanged;
        }

        private void OnObservedVideoPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(VideoItem.Thumbnail) or nameof(VideoItem.ThumbnailPath))
                RefreshThumbnail();
        }

        private void AttachCategoryOptions(object? value)
        {
            if (value is not INotifyCollectionChanged collection || ReferenceEquals(collection, _categoryOptionsSource))
                return;

            _categoryOptionsSource = collection;
            collection.CollectionChanged += OnCategoryOptionsCollectionChanged;
        }

        private void DetachCategoryOptions()
        {
            if (_categoryOptionsSource is null)
                return;

            _categoryOptionsSource.CollectionChanged -= OnCategoryOptionsCollectionChanged;
            _categoryOptionsSource = null;
        }

        private void OnCategoryOptionsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            RefreshCategoryOptions();

        private static void OnVideoPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((VideoCardControl)d).LoadVideoAsync(e.NewValue as string);

        /// <summary>外部修改了 VideoItem 的属性后，调用此方法刷新卡片。</summary>
        public void Refresh()
        {
            RefreshDisplayVideo();
            RefreshTags();
            RefreshThumbnail();
        }

        private void RefreshDisplayVideo()
        {
            var display = Video ?? _loadedVideo;
            SetCurrentValue(DisplayVideoProperty, display);
            ObserveVideo(display);
        }

        private void RefreshTags()
        {
            IEnumerable<string>? tags = Tags ?? DisplayVideo?.Tags;
            SetCurrentValue(DisplayTagsProperty, tags);
        }

        /// <summary>
        /// 根据分类定义集合与当前视频已分配分类，重建浮层的树形选项。
        /// 每次打开浮层也会调用，确保分类页刚做的修改即时生效；已有的展开 / 收起状态会保留。
        /// </summary>
        private void RefreshCategoryOptions()
        {
            var expandedIds = new HashSet<long>();
            CollectExpandedState(CategoryPickOptions, expandedIds);
            var expandAll = CategoryPickOptions.Count == 0;

            CategoryPickOptions.Clear();

            var video = DisplayVideo;
            if (video is null)
                return;

            var assignedIds = video.Categories
                .Select(category => category.Id)
                .ToHashSet();

            var categories = CategoryOptions?
                .GroupBy(category => category.Id)
                .Select(group => group.First())
                .ToList()
                ?? new List<VideoCategory>();

            if (categories.Count == 0)
                return;

            var byId = categories.ToDictionary(category => category.Id);
            var visited = new HashSet<long>();

            var roots = OrderCategories(categories)
                .Where(category => category.ParentId is null || !byId.ContainsKey(category.ParentId.Value))
                .ToList();

            foreach (var root in roots)
            {
                if (!visited.Contains(root.Id))
                {
                    CategoryPickOptions.Add(BuildCategoryPickOption(
                        root, categories, assignedIds, expandedIds, expandAll, visited));
                }
            }

            // 父子成环等异常数据兜底：把未访问到的分类作为根节点展示。
            foreach (var orphan in OrderCategories(categories).Where(category => !visited.Contains(category.Id)))
            {
                CategoryPickOptions.Add(BuildCategoryPickOption(
                    orphan, categories, assignedIds, expandedIds, expandAll, visited));
            }
        }

        private static CategoryPickOption BuildCategoryPickOption(
            VideoCategory category,
            IReadOnlyList<VideoCategory> allCategories,
            HashSet<long> assignedIds,
            HashSet<long> expandedIds,
            bool expandAll,
            HashSet<long> visited)
        {
            var option = new CategoryPickOption(category, assignedIds.Contains(category.Id))
            {
                IsExpanded = expandAll || expandedIds.Contains(category.Id),
            };

            if (!visited.Add(category.Id))
                return option;

            foreach (var child in OrderCategories(allCategories.Where(child => child.ParentId == category.Id)))
            {
                if (visited.Contains(child.Id))
                    continue;

                option.Children.Add(BuildCategoryPickOption(
                    child, allCategories, assignedIds, expandedIds, expandAll, visited));
            }

            return option;
        }

        private static IEnumerable<VideoCategory> OrderCategories(IEnumerable<VideoCategory> categories) =>
            categories
                .OrderBy(category => string.IsNullOrEmpty(category.SortPath) ? "~" : category.SortPath,
                    StringComparer.Ordinal)
                .ThenBy(category => category.Level)
                .ThenBy(category => category.SortOrder)
                .ThenBy(category => category.Name, StringComparer.OrdinalIgnoreCase);

        private static void CollectExpandedState(
            IEnumerable<CategoryPickOption> options,
            ISet<long> expandedIds)
        {
            foreach (var option in options)
            {
                if (option.IsExpanded)
                    expandedIds.Add(option.Category.Id);

                CollectExpandedState(option.Children, expandedIds);
            }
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

            // 3) 本地图片路径（用户绑定的关键截图 / 配套封面）：后台解码，版本号避免快速切换时旧图覆盖新图
            var path = ThumbnailPath;
            if (string.IsNullOrWhiteSpace(path))
                path = video?.ThumbnailPath;

            if (!string.IsNullOrWhiteSpace(path))
            {
                if (string.Equals(path, _decodedThumbnailPath, StringComparison.OrdinalIgnoreCase)
                    && _decodedThumbnail is not null)
                {
                    SetCurrentValue(DisplayThumbnailProperty, _decodedThumbnail);
                    return;
                }

                SetCurrentValue(DisplayThumbnailProperty, null);
                _ = LoadThumbnailAsync(path!, version);
                return;
            }

            // 4) 没有任何图片时使用 Windows 资源管理器展示的系统缩略图，与文件夹里的效果一致。
            if (video is not null && !string.IsNullOrWhiteSpace(video.FilePath))
            {
                if (string.Equals(video.FilePath, _shellThumbnailFilePath, StringComparison.OrdinalIgnoreCase)
                    && _shellThumbnail is not null)
                {
                    SetCurrentValue(DisplayThumbnailProperty, _shellThumbnail);
                    return;
                }

                SetCurrentValue(DisplayThumbnailProperty, null);
                _ = LoadShellThumbnailAsync(video.FilePath, version);
                return;
            }

            SetCurrentValue(DisplayThumbnailProperty, null);
        }

        private async Task LoadThumbnailAsync(string path, int version)
        {
            try
            {
                var image = await VideoFileService.LoadThumbnailAsync(path, ThumbnailDecodeWidth).ConfigureAwait(true);
                if (image is not null)
                {
                    _decodedThumbnailPath = path;
                    _decodedThumbnail = image;
                }

                if (version != _thumbnailVersion)
                    return;
                SetCurrentValue(DisplayThumbnailProperty, image);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"缩略图加载失败：{path}，{ex.Message}");
            }
        }

        private async Task LoadShellThumbnailAsync(string videoPath, int version)
        {
            try
            {
                var image = await ShellThumbnailService
                    .LoadAsync(videoPath)
                    .ConfigureAwait(true);

                _shellThumbnailFilePath = videoPath;
                _shellThumbnail = image;

                if (version != _thumbnailVersion)
                    return;
                SetCurrentValue(DisplayThumbnailProperty, image);
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"系统缩略图加载失败：{videoPath}，{ex.Message}");
            }
        }

        // ==================== 内部交互（code-behind 处理，不建内部 ViewModel） ====================

        private void CategoryButton_Click(object sender, RoutedEventArgs e)
        {
            // 打开前刷新，分类页的新增 / 改名 / 删除无需重启即可反映到浮层。
            RefreshCategoryOptions();
        }

        private void CategoryOption_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: CategoryPickOption option } || DisplayVideo is not { } video)
                return;

            var request = new CategoryAssignmentRequest(video, option.Category, !option.IsAssigned);
            if (ToggleCategoryCommand?.CanExecute(request) != true)
                return;

            ToggleCategoryCommand.Execute(request);

            // 命令执行后以视频项的真实状态为准；不重建树，保持浮层展开状态。
            option.IsAssigned = video.HasCategory(option.Category.Id);
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is not ContextMenu menu)
                return;

            // 只有存在用户绑定截图时才允许“恢复默认缩略图”。
            if (ThumbnailResetMenuItem is not null && DisplayVideo is { } video)
            {
                try
                {
                    ThumbnailResetMenuItem.IsEnabled =
                        !string.IsNullOrWhiteSpace(VideoThumbnailService.Instance.GetThumbnailPath(video.FilePath));
                }
                catch (Exception ex)
                {
                    AppLogger.Warning($"读取缩略图绑定失败：{video.FilePath}，{ex.Message}");
                    ThumbnailResetMenuItem.IsEnabled = false;
                }
            }

            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }

        /// <summary>菜单「选择缩略图」：把用户选择的关键截图绑定为视频缩略图。</summary>
        private void ChooseThumbnailMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (DisplayVideo is not { } video)
                return;

            var dialog = new OpenFileDialog
            {
                Title = "选择视频缩略图",
                Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };

            var owner = Window.GetWindow(this);
            var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (result != true)
                return;

            try
            {
                VideoThumbnailService.Instance.BindThumbnail(video.FilePath, dialog.FileName);
                ApplyThumbnail(video, dialog.FileName);
            }
            catch (Exception ex)
            {
                AppLogger.Error("设置视频缩略图失败", ex);
                MessageBox.Show(
                    $"设置缩略图失败：{ex.Message}",
                    "拾镜",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        /// <summary>菜单「恢复默认缩略图」：取消绑定，恢复配套封面图 / 系统缩略图。</summary>
        private void ResetThumbnailMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (DisplayVideo is not { } video)
                return;

            try
            {
                VideoThumbnailService.Instance.ClearThumbnail(video.FilePath);
            }
            catch (Exception ex)
            {
                AppLogger.Error("清除视频缩略图绑定失败", ex);
                MessageBox.Show(
                    $"恢复默认缩略图失败：{ex.Message}",
                    "拾镜",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            ApplyThumbnail(video, FileService.FindThumbnailPath(video));
        }

        /// <summary>更新数据项的缩略图路径并重新加载（没有路径时自动回退到系统缩略图）。</summary>
        private void ApplyThumbnail(VideoItem video, string? thumbnailPath)
        {
            video.Thumbnail = null;
            video.ThumbnailPath = thumbnailPath;
            RefreshThumbnail();
        }

        /// <summary>
        /// 单击卡片：选中视频（截图快捷键作用于选中的卡片）；双击：打开视频。
        /// </summary>
        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (DisplayVideo is not { } video)
                return;

            if (SelectCommand?.CanExecute(video) == true)
                SelectCommand.Execute(video);

            if (e.ClickCount == 2)
            {
                OpenVideo(video);
                e.Handled = true;
            }
        }

        // ==================== 截图独立窗口 ====================

        /// <summary>点击缩略图左上角「N 张」角标：直接打开独立截图窗口。</summary>
        private void SnapshotButton_Click(object sender, RoutedEventArgs e) => OpenSnapshotsWindow();

        /// <summary>菜单「查看截图...」：打开独立的截图查看 / 管理窗口。</summary>
        private void ViewSnapshotsMenuItem_Click(object sender, RoutedEventArgs e) => OpenSnapshotsWindow();

        private void OpenSnapshotsWindow()
        {
            if (DisplayVideo is not { } video)
                return;

            if (_snapshotWindow is { IsLoaded: true } existing)
            {
                existing.Activate();
                return;
            }

            var window = new VideoSnapshotsWindow(video);
            var owner = Window.GetWindow(this);
            if (owner is not null)
                window.Owner = owner;

            window.Closed += (_, _) => _snapshotWindow = null;
            _snapshotWindow = window;
            window.Show();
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
