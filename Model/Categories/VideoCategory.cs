using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Prism.Mvvm;

namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 视频分类。分类支持任意层级：<see cref="ParentId"/> 指向父分类，<see cref="Children"/> 为子分类。
    /// <see cref="Level"/> 是由树结构计算出的层级（1 = 一级分类），不再由用户手工填写。
    /// 数据由 Services.Categories.CategoryRepository 从 SQLite 读写。
    /// </summary>
    public class VideoCategory : BindableBase
    {
        private long _id;
        private string _name = string.Empty;
        private long? _parentId;
        private VideoCategory? _parent;
        private int _level = 1;
        private int _sortOrder;
        private string _description = string.Empty;
        private string _color = "#2563EB";
        private int _videoCount;
        private string _path = string.Empty;
        private string _sortPath = string.Empty;
        private int _descendantCount;
        private bool _isExpanded = true;
        private bool _isSelected;

        public VideoCategory()
        {
            Children.CollectionChanged += OnChildrenChanged;
        }

        /// <summary>数据库主键。</summary>
        public long Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        /// <summary>分类名称（同一父分类下不允许重名，忽略大小写）。</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                    RaisePropertyChanged(nameof(CompactPath));
            }
        }

        /// <summary>父分类主键；为 null 表示一级分类。</summary>
        public long? ParentId
        {
            get => _parentId;
            set
            {
                if (SetProperty(ref _parentId, value))
                    RaisePropertyChanged(nameof(ParentName));
            }
        }

        /// <summary>父分类实例；由分类树构建器填充，一级分类为 null。</summary>
        public VideoCategory? Parent
        {
            get => _parent;
            set
            {
                if (SetProperty(ref _parent, value))
                    RaisePropertyChanged(nameof(ParentName));
            }
        }

        /// <summary>子分类集合（无层级数量限制）。</summary>
        public ObservableCollection<VideoCategory> Children { get; } = new();

        /// <summary>由树结构计算出的层级：1 = 一级分类，2 = 二级分类……</summary>
        public int Level
        {
            get => _level;
            set
            {
                if (SetProperty(ref _level, value))
                {
                    RaisePropertyChanged(nameof(LevelText));
                    RaisePropertyChanged(nameof(LevelDescription));
                }
            }
        }

        /// <summary>同一父分类内的排序序号，数值越小越靠前。</summary>
        public int SortOrder
        {
            get => _sortOrder;
            set => SetProperty(ref _sortOrder, value);
        }

        /// <summary>分类说明，可为空。</summary>
        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        /// <summary>分类标识色（#RRGGBB），用于列表与视频卡片。</summary>
        public string Color
        {
            get => _color;
            set => SetProperty(ref _color, value);
        }

        /// <summary>已分配该分类的视频数量（由数据库聚合查询填充）。</summary>
        public int VideoCount
        {
            get => _videoCount;
            set
            {
                if (SetProperty(ref _videoCount, value))
                    RaisePropertyChanged(nameof(VideoCountText));
            }
        }

        /// <summary>从一级分类到当前分类的完整路径，例如「旅行 / 日本 / 京都」。</summary>
        public string Path
        {
            get => _path;
            set
            {
                if (SetProperty(ref _path, value))
                    RaisePropertyChanged(nameof(CompactPath));
            }
        }

        /// <summary>
        /// 卡片上显示的紧凑路径：层级较浅时显示完整路径；超过 4 级时只保留前两级和最后两级，
        /// 中间用 ... 代替，例如「一级 / 二级 / ... / 五级 / 六级」。
        /// </summary>
        public string CompactPath
        {
            get
            {
                var segments = new List<string>();
                var visited = new HashSet<long>();
                for (var current = this; current is not null && visited.Add(current.Id); current = current.Parent)
                    segments.Add(current.Name);
                segments.Reverse();

                // 某些轻量场景只赋了 Path、没有建立 Parent 引用，回退到按路径拆分。
                if (segments.Count <= 1 && !string.IsNullOrWhiteSpace(Path))
                    segments = Path.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries).ToList();

                if (segments.Count <= 4)
                    return string.Join(" / ", segments);

                return $"{segments[0]} / {segments[1]} / ... / {segments[^2]} / {segments[^1]}";
            }
        }

        /// <summary>
        /// 树结构排序键，例如「0001/0002/0001/」。父级排序号在前，
        /// 用于分类树、卡片分类浮层与分类摘要的前序排序。
        /// </summary>
        public string SortPath
        {
            get => _sortPath;
            set => SetProperty(ref _sortPath, value);
        }

        /// <summary>全部子孙分类数量（不含自身）。</summary>
        public int DescendantCount
        {
            get => _descendantCount;
            set
            {
                if (SetProperty(ref _descendantCount, value))
                    RaisePropertyChanged(nameof(DescendantCountText));
            }
        }

        /// <summary>TreeView 中是否展开。</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        /// <summary>TreeView 中是否选中。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>直接子分类数量。</summary>
        public int DirectChildCount => Children.Count;

        /// <summary>是否包含子分类。</summary>
        public bool HasChildren => Children.Count > 0;

        /// <summary>是否是一级分类。</summary>
        public bool IsRoot => ParentId is null;

        /// <summary>父分类名称；一级分类显示「（一级分类）」。</summary>
        public string ParentName => Parent?.Name
            ?? (ParentId is null ? "（一级分类）" : "（未知父分类）");

        /// <summary>列表中的等级徽标文本。</summary>
        public string LevelText => $"Lv.{Level}";

        /// <summary>详情面板中的等级说明。</summary>
        public string LevelDescription => $"第 {Level} 级";

        /// <summary>列表中的视频数量文本。</summary>
        public string VideoCountText => $"{VideoCount} 个视频";

        /// <summary>子分类数量文本。</summary>
        public string ChildCountText => $"{DirectChildCount} 个子分类";

        /// <summary>子孙分类数量文本。</summary>
        public string DescendantCountText => $"{DescendantCount} 个子孙分类";

        public VideoCategory Clone() => new()
        {
            Id = Id,
            Name = Name,
            ParentId = ParentId,
            Level = Level,
            SortOrder = SortOrder,
            Description = Description,
            Color = Color,
            VideoCount = VideoCount,
            Path = Path,
            SortPath = SortPath,
            DescendantCount = DescendantCount,
        };

        private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(DirectChildCount));
            RaisePropertyChanged(nameof(HasChildren));
            RaisePropertyChanged(nameof(ChildCountText));
        }
    }
}
