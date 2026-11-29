using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Prism.Mvvm;

namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 卡片分类浮层中的树节点：分类信息 + 当前视频是否已分配 + 子分类。
    /// </summary>
    public sealed class CategoryPickOption : BindableBase
    {
        private bool _isAssigned;
        private bool _isExpanded = true;

        public CategoryPickOption(VideoCategory category, bool isAssigned)
        {
            Category = category;
            _isAssigned = isAssigned;
            Children.CollectionChanged += OnChildrenChanged;
        }

        public VideoCategory Category { get; }

        /// <summary>子分类节点，浮层以树形结构展示。</summary>
        public ObservableCollection<CategoryPickOption> Children { get; } = new();

        public string Name => Category.Name;

        /// <summary>完整层级路径，用于悬浮提示。</summary>
        public string Path => Category.Path;

        public string LevelText => Category.LevelText;

        public string Color => Category.Color;

        /// <summary>是否已分配到当前视频。</summary>
        public bool IsAssigned
        {
            get => _isAssigned;
            set => SetProperty(ref _isAssigned, value);
        }

        /// <summary>浮层中是否展开子分类。</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        public bool HasChildren => Children.Count > 0;

        private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            RaisePropertyChanged(nameof(HasChildren));
    }
}
