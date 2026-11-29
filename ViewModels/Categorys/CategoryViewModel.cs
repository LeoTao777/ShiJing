using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using Prism.Commands;
using Prism.Mvvm;
using ShiJing.Model.Categories;
using ShiJing.Services.Categories;
using ShiJing.Utils.Logger;

namespace ShiJing.ViewModels.Categorys
{
    /// <summary>
    /// 分类管理页 ViewModel：支持任意层级的分类树（一级 / 二级 / 三级……），
    /// 并通过树节点选择查看层级、父分类、子孙分类与视频数量等详细信息。
    /// 所有数据都通过 <see cref="CategoryService"/> 实时读写 SQLite。
    /// </summary>
    public class CategoryViewModel : BindableBase
    {
        private readonly CategoryService _categoryService = CategoryService.Instance;

        private VideoCategory? _selectedCategory;
        private CategoryParentOption? _selectedParentOption;
        private string _editName = string.Empty;
        private int _editSortOrder;
        private string _editDescription = string.Empty;
        private string _editColor = "#2563EB";
        private string _statusMessage = string.Empty;
        private bool _isStatusError;
        private bool _syncingTreeSelection;
        private bool _syncingParentOption;

        public CategoryViewModel()
        {
            RootCategories = new ObservableCollection<VideoCategory>();
            Categories = new ObservableCollection<VideoCategory>();
            ParentOptions = new ObservableCollection<CategoryParentOption>();
            CategoryColors = new ObservableCollection<string>(CategoryService.AvailableColors);

            NewRootCategoryCommand = new DelegateCommand(() => CreateCategory(null));
            NewChildCategoryCommand = new DelegateCommand(
                () => CreateCategory(SelectedCategory?.Id),
                () => SelectedCategory is not null);
            SaveCommand = new DelegateCommand(SaveCategory, () => SelectedCategory is not null);
            DeleteCommand = new DelegateCommand(DeleteCategory, () => SelectedCategory is not null);
            RefreshCommand = new DelegateCommand(() => LoadCategories());

            // 视频页分配 / 取消分类后，只刷新数量，避免覆盖正在编辑的表单。
            _categoryService.VideoCategoriesChanged += OnVideoCategoriesChanged;
        }

        /// <summary>一级分类集合，绑定到 TreeView；子分类通过 Children 递归展示。</summary>
        public ObservableCollection<VideoCategory> RootCategories { get; }

        /// <summary>树的扁平前序集合，用于父分类选项、查找和数量刷新。</summary>
        public ObservableCollection<VideoCategory> Categories { get; }

        /// <summary>「上级分类」下拉框选项（含一级分类选项，并排除自身及子孙）。</summary>
        public ObservableCollection<CategoryParentOption> ParentOptions { get; }

        /// <summary>分类颜色可选值。</summary>
        public ObservableCollection<string> CategoryColors { get; }

        public DelegateCommand NewRootCategoryCommand { get; }

        public DelegateCommand NewChildCategoryCommand { get; }

        public DelegateCommand SaveCommand { get; }

        public DelegateCommand DeleteCommand { get; }

        public DelegateCommand RefreshCommand { get; }

        /// <summary>当前选中的树节点。</summary>
        public VideoCategory? SelectedCategory
        {
            get => _selectedCategory;
            private set
            {
                if (ReferenceEquals(_selectedCategory, value))
                    return;

                var previous = _selectedCategory;
                if (!SetProperty(ref _selectedCategory, value))
                    return;

                _syncingTreeSelection = true;
                try
                {
                    if (previous is not null)
                        previous.IsSelected = false;
                    if (value is not null)
                    {
                        value.IsSelected = true;
                        ExpandAncestors(value);
                    }
                }
                finally
                {
                    _syncingTreeSelection = false;
                }

                BuildParentOptions(value);
                LoadEditor(value);

                SaveCommand.RaiseCanExecuteChanged();
                DeleteCommand.RaiseCanExecuteChanged();
                NewChildCategoryCommand.RaiseCanExecuteChanged();
                RaisePropertyChanged(nameof(IsEditing));
            }
        }

        public bool IsEditing => SelectedCategory is not null;

        public string EditName
        {
            get => _editName;
            set => SetProperty(ref _editName, value);
        }

        public int EditSortOrder
        {
            get => _editSortOrder;
            set => SetProperty(ref _editSortOrder, value);
        }

        public string EditDescription
        {
            get => _editDescription;
            set => SetProperty(ref _editDescription, value);
        }

        public string EditColor
        {
            get => _editColor;
            set => SetProperty(ref _editColor, value);
        }

        /// <summary>当前选择的上级分类；ParentId 为 null 表示一级分类。</summary>
        public CategoryParentOption? SelectedParentOption
        {
            get => _selectedParentOption;
            set
            {
                if (SetProperty(ref _selectedParentOption, value) && !_syncingParentOption)
                    RaisePropertyChanged(nameof(SelectedParentText));
            }
        }

        /// <summary>详情面板中显示的上级分类提示。</summary>
        public string SelectedParentText => SelectedParentOption?.Category?.Name ?? "（一级分类）";

        public string StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (SetProperty(ref _statusMessage, value))
                    RaisePropertyChanged(nameof(HasStatusMessage));
            }
        }

        public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

        public bool IsStatusError
        {
            get => _isStatusError;
            private set => SetProperty(ref _isStatusError, value);
        }

        public bool HasCategories => Categories.Count > 0;

        /// <summary>页面加载 / 重新进入时从数据库读取分类树。</summary>
        public void Load() => LoadCategories();

        /// <summary>由 TreeView 的 SelectedItemChanged 调用。</summary>
        public void SelectCategoryFromTree(VideoCategory? category)
        {
            if (_syncingTreeSelection)
                return;

            SelectedCategory = category;
        }

        private void LoadCategories(long? selectId = null)
        {
            try
            {
                var targetId = selectId ?? SelectedCategory?.Id;
                var expandedIds = Categories
                    .Where(category => category.IsExpanded)
                    .Select(category => category.Id)
                    .ToHashSet();

                var tree = _categoryService.GetTree();

                Categories.Clear();
                foreach (var category in tree.Flattened)
                    Categories.Add(category);

                RootCategories.Clear();
                foreach (var root in tree.Roots)
                    RootCategories.Add(root);

                foreach (var category in Categories)
                {
                    category.IsExpanded = category.Level == 1 || expandedIds.Contains(category.Id);
                    category.IsSelected = category.Id == targetId;
                }

                var selected = targetId.HasValue
                    ? Categories.FirstOrDefault(category => category.Id == targetId.Value)
                    : null;
                selected ??= RootCategories.FirstOrDefault() ?? Categories.FirstOrDefault();
                SelectedCategory = selected;

                if (Categories.Count == 0)
                {
                    LoadEditor(null);
                    SetStatus("还没有分类。点击「新增一级分类」开始定义。", false);
                }
                else
                {
                    var maxLevel = Categories.Max(category => category.Level);
                    SetStatus($"共 {Categories.Count} 个分类，最大层级 {maxLevel} 级，数据已从数据库刷新。", false);
                }

                RaisePropertyChanged(nameof(HasCategories));
            }
            catch (Exception ex)
            {
                AppLogger.Error("读取分类树失败", ex);
                SetStatus($"读取分类失败：{ex.Message}", true);
            }
        }

        private void CreateCategory(long? parentId)
        {
            try
            {
                var siblings = Categories.Where(category => category.ParentId == parentId);
                var existingNames = siblings
                    .Select(category => category.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var baseName = parentId is null ? "新分类" : "新子分类";
                var name = baseName;
                var index = 2;
                while (existingNames.Contains(name))
                    name = $"{baseName} {index++}";

                var color = CategoryColors[Categories.Count % CategoryColors.Count];
                var created = _categoryService.CreateCategory(name, parentId, string.Empty, color);

                LoadCategories(created.Id);
                SetStatus(
                    parentId is null
                        ? "已创建一级分类，请修改名称、排序等信息后点击「保存」。"
                        : "已创建子分类，请修改名称、排序等信息后点击「保存」。",
                    false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("新增分类失败", ex);
                SetStatus($"新增分类失败：{ex.Message}", true);
            }
        }

        private void SaveCategory()
        {
            if (SelectedCategory is null)
                return;

            try
            {
                var updated = SelectedCategory.Clone();
                updated.Name = EditName;
                updated.ParentId = SelectedParentOption?.ParentId;
                updated.SortOrder = EditSortOrder;
                updated.Description = EditDescription;
                updated.Color = EditColor;

                _categoryService.UpdateCategory(updated);

                // 从数据库重新读取，确保界面反映的是持久化后的真实树结构。
                LoadCategories(updated.Id);
                SetStatus("分类已保存。", false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("保存分类失败", ex);
                SetStatus($"保存失败：{ex.Message}", true);
            }
        }

        private void DeleteCategory()
        {
            if (SelectedCategory is null)
                return;

            var name = SelectedCategory.Name;
            var hasChildren = SelectedCategory.HasChildren;
            var message = hasChildren
                ? $"确定删除分类「{name}」及其全部子分类吗？\n相关视频分类关联会一并删除，但不会删除任何视频文件。"
                : $"确定删除分类「{name}」吗？\n该分类与视频的关联会一并删除，但不会删除任何视频文件。";

            var result = MessageBox.Show(
                message,
                "删除分类",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;

            try
            {
                _categoryService.DeleteCategory(SelectedCategory.Id);
                LoadCategories();
                SetStatus($"分类「{name}」及其子分类已删除。", false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("删除分类失败", ex);
                SetStatus($"删除失败：{ex.Message}", true);
            }
        }

        private void OnVideoCategoriesChanged(object? sender, VideoCategoryAssignmentEventArgs e)
        {
            try
            {
                // 只更新数量，不重建列表 / 不重置编辑表单。
                var counts = _categoryService.GetCategories()
                    .ToDictionary(category => category.Id, category => category.VideoCount);

                foreach (var category in Categories)
                {
                    if (counts.TryGetValue(category.Id, out var count))
                        category.VideoCount = count;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"刷新分类视频数量失败：{ex.Message}");
            }
        }

        private void BuildParentOptions(VideoCategory? selected)
        {
            _syncingParentOption = true;
            try
            {
                ParentOptions.Clear();
                ParentOptions.Add(new CategoryParentOption(null, "（无，作为一级分类）"));

                if (selected is not null)
                {
                    var excludedIds = CategoryTree.GetSubtreeIds(selected).ToHashSet();
                    foreach (var category in Categories.Where(category => !excludedIds.Contains(category.Id)))
                    {
                        var indent = new string('　', Math.Max(0, category.Level - 1));
                        ParentOptions.Add(new CategoryParentOption(
                            category,
                            $"{indent}{category.LevelText} {category.Name}"));
                    }
                }

                SelectedParentOption = selected is null
                    ? ParentOptions[0]
                    : ParentOptions.FirstOrDefault(option => option.ParentId == selected.ParentId)
                        ?? ParentOptions[0];
            }
            finally
            {
                _syncingParentOption = false;
                RaisePropertyChanged(nameof(SelectedParentText));
            }
        }

        private void LoadEditor(VideoCategory? category)
        {
            EditName = category?.Name ?? string.Empty;
            EditSortOrder = category?.SortOrder ?? 0;
            EditDescription = category?.Description ?? string.Empty;
            EditColor = string.IsNullOrWhiteSpace(category?.Color) ? "#2563EB" : category!.Color;

            RaisePropertyChanged(nameof(IsEditing));
        }

        private static void ExpandAncestors(VideoCategory category)
        {
            for (var parent = category.Parent; parent is not null; parent = parent.Parent)
                parent.IsExpanded = true;
        }

        private void SetStatus(string message, bool isError)
        {
            IsStatusError = isError;
            StatusMessage = message;
        }
    }
}
