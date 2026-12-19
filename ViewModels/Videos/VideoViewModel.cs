using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using ShiJing.Model.Categories;
using ShiJing.Model.Video;
using ShiJing.Services;
using ShiJing.Services.Categories;
using ShiJing.Services.Hotkeys;
using ShiJing.Services.Snapshots;
using ShiJing.Utils.Logger;
using ShiJing.Views.Controls.SegmentedControl;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ShiJing.ViewModels.Videos
{
    /// <summary>
    /// 视频页 ViewModel：扫描文件夹、按分类树 / 关键字筛选、按日期 / 大小 / 时长排序，
    /// 以及卡片右下角的分类分配。
    /// </summary>
    public class VideoViewModel : BindableBase
    {
        private readonly VideoFileService _videoFileService = new();
        private readonly CategoryService _categoryService = CategoryService.Instance;

        /// <summary>当前文件夹中的全部视频（未过滤），分类筛选只作用于展示集合。</summary>
        private readonly List<VideoItem> _allVideos = new();

        /// <summary>分类主键 → 分类实例，用于把数据库中的分配关系映射为 VideoItem.Categories。</summary>
        private readonly Dictionary<long, VideoCategory> _categoryMap = new();

        /// <summary>重建筛选下拉框时抑制联动刷新，避免重复计算。</summary>
        private bool _suppressFilterApply;

        /// <summary>当前文件夹中的视频（已按筛选 / 排序处理），供卡片列表绑定。</summary>
        public ObservableCollection<VideoItem> Videos { get; } = new();

        /// <summary>数据库中的全部分类，供卡片分配浮层使用。</summary>
        public ObservableCollection<VideoCategory> Categories { get; } = new();

        /// <summary>分类筛选浮层的树根：全部分类 / 未分类 / 各一级分类。</summary>
        public ObservableCollection<CategoryFilterNode> CategoryFilterRoots { get; } = new();

        public VideoViewModel()
        {
            SearchCommand = new DelegateCommand<string>(OnSearch);
            OpenFolderCommand = new DelegateCommand(OnOpenFolder);
            OpenItemFolderCommand = new DelegateCommand<VideoItem>(OnOpenItemFolder);
            RemoveVideoCommand = new DelegateCommand<VideoItem>(OnRemoveVideo);
            PlayVideoCommand = new DelegateCommand<VideoItem>(OnPlayVideo);
            ToggleCategoryCommand = new DelegateCommand<CategoryAssignmentRequest>(OnToggleCategory);
            SelectVideoCommand = new DelegateCommand<VideoItem>(OnSelectVideo);

            // 分类页新增 / 修改 / 删除分类后，这里同步筛选下拉框与卡片分类。
            _categoryService.CategoriesChanged += OnCategoriesChanged;

            // 全局截图快捷键（GlobalHotkeyService）：按下时抓当前选中视频的一帧并设为缩略图。
            GlobalHotkeyService.Instance.HotkeyPressed += OnCaptureHotkeyPressed;

            // 每次进入应用时从数据库读取分类（不依赖进程内缓存）。
            LoadCategories();
        }

        private string _selectedFilter = "全部";

        /// <summary>
        /// 当前选中的筛选/排序项标题（与 SegmentedControl.SelectedValue 双向绑定）。
        /// </summary>
        public string SelectedFilter
        {
            get => _selectedFilter;
            set
            {
                if (SetProperty(ref _selectedFilter, value))
                    ApplyView();
            }
        }

        private SegmentedSortDirection _sortDirection = SegmentedSortDirection.None;

        /// <summary>
        /// 当前排序方向（与 SegmentedControl.SortDirection 双向绑定）。
        /// 选中排序项（按日期/按大小/按时长）时为正向或逆向，选中其他项时为 None。
        /// </summary>
        public SegmentedSortDirection SortDirection
        {
            get => _sortDirection;
            set
            {
                if (SetProperty(ref _sortDirection, value))
                    ApplyView();
            }
        }

        private string _searchText = string.Empty;

        /// <summary>搜索关键字，同时匹配文件名与已分配的分类名称。</summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                    ApplyView();
            }
        }

        private CategoryFilterOption _selectedCategoryFilter = CategoryFilterOption.All;

        /// <summary>当前分类筛选选项（全部 / 未分类 / 具体分类）。</summary>
        public CategoryFilterOption SelectedCategoryFilter
        {
            get => _selectedCategoryFilter;
            set
            {
                if (!SetProperty(ref _selectedCategoryFilter, value))
                    return;

                MarkCategoryFilterSelection();
                RaisePropertyChanged(nameof(CategoryFilterSummary));

                if (!_suppressFilterApply)
                    ApplyView();
            }
        }

        /// <summary>筛选按钮上显示的当前分类筛选条件。</summary>
        public string CategoryFilterSummary => SelectedCategoryFilter.IsUnassigned
            ? "未分类"
            : SelectedCategoryFilter.Category is { } category
                ? category.CompactPath
                : "全部分类";

        /// <summary>由筛选浮层点击树节点时调用。</summary>
        public void SelectCategoryFilter(CategoryFilterNode node)
        {
            if (node is not null)
                SelectedCategoryFilter = node.Option;
        }

        private int totalCount;
        public int TotalCount
        {
            get => totalCount;
            set => SetProperty(ref totalCount, value);
        }

        private string selectedValue = "all";
        public string SelectedValue
        {
            get => selectedValue;
            set => SetProperty(ref selectedValue, value);
        }

        public DelegateCommand<string> SearchCommand { get; }
        public DelegateCommand OpenFolderCommand { get; }

        /// <summary>卡片菜单：打开文件所在位置。</summary>
        public DelegateCommand<VideoItem> OpenItemFolderCommand { get; }

        /// <summary>卡片菜单：从列表移除记录（不删除磁盘文件）。</summary>
        public DelegateCommand<VideoItem> RemoveVideoCommand { get; }

        /// <summary>卡片菜单 / 双击缩略图：播放视频。</summary>
        public DelegateCommand<VideoItem> PlayVideoCommand { get; }

        /// <summary>卡片右下角分类浮层：分配 / 取消分配分类。</summary>
        public DelegateCommand<CategoryAssignmentRequest> ToggleCategoryCommand { get; }

        /// <summary>单击视频卡片：设为当前选中（截图快捷键作用于选中的视频）。</summary>
        public DelegateCommand<VideoItem> SelectVideoCommand { get; }

        private VideoItem? _selectedVideo;

        /// <summary>当前选中的视频卡片；未选中时为 null。</summary>
        public VideoItem? SelectedVideo
        {
            get => _selectedVideo;
            private set => SetProperty(ref _selectedVideo, value);
        }

        private void OnSelectVideo(VideoItem? video)
        {
            if (video is null || ReferenceEquals(SelectedVideo, video))
                return;

            if (SelectedVideo is { } previous)
                previous.IsSelected = false;

            video.IsSelected = true;
            SelectedVideo = video;
        }

        /// <summary>
        /// 全局截图快捷键触发：弹出屏幕框选截图，保存为选中视频的截图并绑定为缩略图。
        /// </summary>
        private async void OnCaptureHotkeyPressed(object? sender, EventArgs e)
        {
            var video = SelectedVideo ?? (Videos.Count == 1 ? Videos[0] : null);
            if (video is null)
            {
                AppLogger.Warning("按下截图快捷键，但没有选中的视频卡片");
                ShowNotice("请先在视频页选中一个视频卡片，再按截图快捷键框选画面。");
                return;
            }

            await CaptureAndBindAsync(video);
        }

        private bool _isCapturing;

        /// <summary>屏幕框选截图 → 入截图库 → 设为缩略图，成功后同步刷新卡片显示。</summary>
        private async Task CaptureAndBindAsync(VideoItem video)
        {
            if (_isCapturing)
                return;

            _isCapturing = true;
            try
            {
                AppLogger.Info($"开始屏幕截图：{video.FilePath}");

                var snapshot = await SnapshotService.Instance.CaptureScreenAsync(video.FilePath);
                if (snapshot is null)
                {
                    AppLogger.Info("已取消屏幕截图");
                    return;
                }

                SnapshotService.Instance.BindSnapshot(snapshot);

                // 修改 VideoItem 的属性，卡片订阅了 PropertyChanged 后会自动刷新封面与角标。
                video.Thumbnail = null;
                video.ThumbnailPath = snapshot.FilePath;
                video.SnapshotCount = SnapshotService.Instance.GetSnapshotCount(video.FilePath);

                AppLogger.Info($"截图已保存并设为缩略图：{snapshot.FilePath}");
            }
            catch (Exception ex)
            {
                AppLogger.Error($"屏幕截图失败：{video.FilePath}", ex);
                ShowNotice($"截图失败：{ex.Message}");
            }
            finally
            {
                _isCapturing = false;
            }
        }

        /// <summary>应用不在前台时不弹窗打断，只记日志。</summary>
        private static void ShowNotice(string message)
        {
            var owner = Application.Current?.MainWindow;
            if (owner is not null && !owner.IsActive)
                return;

            if (owner is null)
                MessageBox.Show(message, "拾镜", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show(owner, message, "拾镜", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnSearch(string query)
        {
            SearchText = query ?? string.Empty;
        }

        /// <summary>
        /// 页面加载 / 重新进入时从数据库刷新分类与分配关系。
        /// </summary>
        public void Reload() => LoadCategories();

        /// <summary>
        /// 从数据库重新读取分类，重建分类筛选树，并同步所有已加载视频的分类。
        /// 已选中的筛选项会按主键保留（分类改名 / 改层级后仍然选中同一分类）。
        /// </summary>
        private void LoadCategories()
        {
            try
            {
                var selectedId = _selectedCategoryFilter?.CategoryId;
                var wasUnassigned = _selectedCategoryFilter?.IsUnassigned == true;

                var tree = _categoryService.GetTree();

                Categories.Clear();
                _categoryMap.Clear();
                foreach (var category in tree.Flattened)
                {
                    Categories.Add(category);
                    _categoryMap[category.Id] = category;
                }

                _suppressFilterApply = true;
                BuildCategoryFilterTree(tree.Roots);

                var selectedOption = selectedId.HasValue
                    ? FindCategoryFilterOption(node => node.Option.CategoryId == selectedId.Value)
                    : null;
                SelectedCategoryFilter = selectedOption
                    ?? (wasUnassigned ? CategoryFilterOption.Unassigned : CategoryFilterOption.All);
                _suppressFilterApply = false;

                MarkCategoryFilterSelection();
                ReloadAssignments();
                ApplyView();
            }
            catch (Exception ex)
            {
                _suppressFilterApply = false;
                AppLogger.Error("加载分类失败", ex);
            }
        }

        /// <summary>构建「全部分类 / 未分类 / 分类树」的筛选浮层数据。</summary>
        private void BuildCategoryFilterTree(IReadOnlyList<VideoCategory> roots)
        {
            CategoryFilterRoots.Clear();
            CategoryFilterRoots.Add(new CategoryFilterNode(CategoryFilterOption.All));
            CategoryFilterRoots.Add(new CategoryFilterNode(CategoryFilterOption.Unassigned));

            foreach (var root in roots)
                CategoryFilterRoots.Add(BuildCategoryFilterNode(root));
        }

        private static CategoryFilterNode BuildCategoryFilterNode(VideoCategory category)
        {
            var node = new CategoryFilterNode(CategoryFilterOption.FromCategory(category));
            foreach (var child in category.Children)
                node.Children.Add(BuildCategoryFilterNode(child));
            return node;
        }

        private CategoryFilterOption? FindCategoryFilterOption(Func<CategoryFilterNode, bool> predicate)
        {
            foreach (var node in EnumerateCategoryFilterNodes(CategoryFilterRoots))
            {
                if (predicate(node))
                    return node.Option;
            }

            return null;
        }

        private void MarkCategoryFilterSelection()
        {
            foreach (var node in EnumerateCategoryFilterNodes(CategoryFilterRoots))
            {
                node.IsSelected = node.Option.IsUnassigned == SelectedCategoryFilter.IsUnassigned
                    && node.Option.CategoryId == SelectedCategoryFilter.CategoryId;
            }
        }

        private static IEnumerable<CategoryFilterNode> EnumerateCategoryFilterNodes(
            IEnumerable<CategoryFilterNode> nodes)
        {
            foreach (var node in nodes)
            {
                yield return node;
                foreach (var child in EnumerateCategoryFilterNodes(node.Children))
                    yield return child;
            }
        }

        /// <summary>把数据库中的视频分类关系填充到已加载的视频项。</summary>
        private void ReloadAssignments()
        {
            if (_allVideos.Count == 0)
                return;

            try
            {
                var assignments = _categoryService.GetAssignments(
                    _allVideos.Select(video => video.FilePath));

                foreach (var video in _allVideos)
                {
                    if (!assignments.TryGetValue(video.FilePath, out var categoryIds))
                    {
                        video.SetCategories(Array.Empty<VideoCategory>());
                        continue;
                    }

                    var categories = categoryIds
                        .Select(id => _categoryMap.TryGetValue(id, out var category) ? category : null)
                        .Where(category => category is not null)
                        .Select(category => category!)
                        .ToList();
                    video.SetCategories(categories);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("读取视频分类失败", ex);
            }
        }

        /// <summary>
        /// 按关键字与分类筛选，再按当前排序项排列，并增量同步到展示集合。
        /// 尽量复用已有卡片对象，避免缩略图被反复解码。
        /// </summary>
        private void ApplyView()
        {
            IEnumerable<VideoItem> query = _allVideos;

            var filter = SelectedCategoryFilter;
            if (filter?.IsUnassigned == true)
            {
                query = query.Where(video => !video.HasCategories);
            }
            else if (filter?.Category is { } selectedCategory)
            {
                query = query.Where(video => video.HasCategory(selectedCategory.Id));
            }

            var keyword = SearchText?.Trim();
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                query = query.Where(video =>
                    video.FileName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                    || video.Categories.Any(category =>
                        category.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            }

            var target = ApplySort(query).ToList();
            SyncVisibleVideos(target);
        }

        /// <summary>按筛选栏的选中项与排序方向排序。</summary>
        private IEnumerable<VideoItem> ApplySort(IEnumerable<VideoItem> source)
        {
            var descending = SortDirection == SegmentedSortDirection.Descending;

            if (SortDirection == SegmentedSortDirection.None)
                return source.OrderByDescending(item => item.ModifiedTime);

            switch (SelectedFilter)
            {
                case "按大小":
                    return SortBy(source, item => item.FileSizeBytes, descending);

                case "按时长":
                    return SortBy(
                            source.Where(item => item.Duration.HasValue),
                            item => item.Duration!.Value,
                            descending)
                        .Concat(source.Where(item => !item.Duration.HasValue)
                            .OrderByDescending(item => item.ModifiedTime));

                case "按日期":
                case "最近":
                default:
                    return SortBy(source, item => item.ModifiedTime, descending);
            }
        }

        private static IEnumerable<VideoItem> SortBy<T>(
            IEnumerable<VideoItem> source,
            Func<VideoItem, T> keySelector,
            bool descending) where T : IComparable<T>
            => descending
                ? source.OrderByDescending(keySelector)
                : source.OrderBy(keySelector);

        /// <summary>
        /// 把展示集合同步为目标列表：先移除被过滤掉的项，再原地移动 / 插入，
        /// 未变化的卡片实例保持不动，从而避免缩略图重新解码。
        /// </summary>
        private void SyncVisibleVideos(IReadOnlyList<VideoItem> target)
        {
            for (var index = Videos.Count - 1; index >= 0; index--)
            {
                if (!target.Contains(Videos[index]))
                    Videos.RemoveAt(index);
            }

            for (var index = 0; index < target.Count; index++)
            {
                var item = target[index];
                if (index < Videos.Count && ReferenceEquals(Videos[index], item))
                    continue;

                var oldIndex = Videos.IndexOf(item);
                if (oldIndex >= 0)
                    Videos.Move(oldIndex, index);
                else
                    Videos.Insert(index, item);
            }
        }

        private async void OnOpenFolder()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "打开视频文件夹",
            };
            if (dialog.ShowDialog() != true)
                return;

            try
            {
                // 扫描读取文件基本信息、ffprobe 时长与缩略图路径；图片解码由卡片按需在后台完成。
                var items = await _videoFileService.ScanFolderAsync(dialog.FolderName);

                _allVideos.Clear();
                _allVideos.AddRange(items);

                if (SelectedVideo is { } previousSelection)
                {
                    previousSelection.IsSelected = false;
                    SelectedVideo = null;
                }

                // 打开文件夹时也重新读取分类与分配关系，确保使用数据库中的最新定义。
                LoadCategories();
                TotalCount = _allVideos.Count;
                AppLogger.Info($"已加载 {_allVideos.Count} 个视频：{dialog.FolderName}");
            }
            catch (Exception ex)
            {
                AppLogger.Error("加载视频文件夹失败", ex);
                MessageBox.Show($"加载视频失败：{ex.Message}", "拾镜", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnToggleCategory(CategoryAssignmentRequest? request)
        {
            if (request?.Video is not { } video || request.Category is not { } category)
                return;

            if (!_categoryMap.TryGetValue(category.Id, out var liveCategory))
            {
                LoadCategories();
                return;
            }

            if (video.HasCategory(category.Id) == request.Assigned)
                return;

            try
            {
                _categoryService.SetVideoCategory(video.FilePath, category.Id, request.Assigned);
                if (request.Assigned)
                    video.AddCategory(liveCategory);
                else
                    video.RemoveCategory(category.Id);

                ApplyView();
            }
            catch (Exception ex)
            {
                AppLogger.Error("保存视频分类失败", ex);
                MessageBox.Show($"保存分类失败：{ex.Message}", "拾镜", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnCategoriesChanged(object? sender, EventArgs e) => LoadCategories();

        private void OnOpenItemFolder(VideoItem item)
        {
            if (item is null || !File.Exists(item.FilePath))
                return;

            Launch("explorer.exe", $"/select,\"{item.FilePath}\"");
        }

        private void OnRemoveVideo(VideoItem item)
        {
            if (item is null)
                return;

            if (ReferenceEquals(SelectedVideo, item))
            {
                item.IsSelected = false;
                SelectedVideo = null;
            }

            _allVideos.Remove(item);
            Videos.Remove(item);
            TotalCount = _allVideos.Count;
        }

        private void OnPlayVideo(VideoItem item)
        {
            if (item is null || !File.Exists(item.FilePath))
                return;

            Launch(item.FilePath);
        }

        private static void Launch(string fileName, string? arguments = null)
        {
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
