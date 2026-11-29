using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Prism.Mvvm;

namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 视频页分类筛选浮层中的树节点。
    /// 根节点包含「全部分类」「未分类」以及各一级分类，子分类通过 Children 递归展示。
    /// </summary>
    public sealed class CategoryFilterNode : BindableBase
    {
        private bool _isSelected;
        private bool _isExpanded = true;

        public CategoryFilterNode(CategoryFilterOption option)
        {
            Option = option;
            Children.CollectionChanged += OnChildrenChanged;
        }

        public CategoryFilterOption Option { get; }

        public ObservableCollection<CategoryFilterNode> Children { get; } = new();

        /// <summary>对应的分类；「全部分类」「未分类」节点为 null。</summary>
        public VideoCategory? Category => Option.Category;

        /// <summary>当前节点是否就是正在使用的筛选条件。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>浮层中是否展开子分类。</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        /// <summary>显示名称：分类节点显示分类名，特殊节点显示「全部分类」/「未分类」。</summary>
        public string Name => Option.Category?.Name ?? Option.Title;

        /// <summary>分类标识色；特殊节点使用强调色。</summary>
        public string Color => Option.Category?.Color ?? "#2563EB";

        /// <summary>层级徽标；特殊节点为空。</summary>
        public string LevelText => Option.Category?.LevelText ?? string.Empty;

        /// <summary>完整层级路径，用于悬浮提示。</summary>
        public string Path => Option.Category?.Path ?? Option.Title;

        public bool HasChildren => Children.Count > 0;

        private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            RaisePropertyChanged(nameof(HasChildren));
    }
}
