namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 视频页「分类筛选」下拉框的选项：全部 / 未分类 / 具体分类。
    /// </summary>
    public sealed class CategoryFilterOption
    {
        private CategoryFilterOption(string title, VideoCategory? category, bool isUnassigned)
        {
            Title = title;
            Category = category;
            IsUnassigned = isUnassigned;
        }

        /// <summary>全部分类（不做分类过滤）。</summary>
        public static CategoryFilterOption All { get; } = new("全部分类", null, false);

        /// <summary>仅显示尚未分配任何分类的视频。</summary>
        public static CategoryFilterOption Unassigned { get; } = new("未分类", null, true);

        /// <summary>下拉框显示文本。</summary>
        public string Title { get; }

        /// <summary>对应的分类；全部 / 未分类时为 null。</summary>
        public VideoCategory? Category { get; }

        /// <summary>是否为「未分类」选项。</summary>
        public bool IsUnassigned { get; }

        /// <summary>分类主键；全部 / 未分类时为 null。</summary>
        public long? CategoryId => Category?.Id;

        /// <summary>为具体分类创建选项，标题带上完整层级路径。</summary>
        public static CategoryFilterOption FromCategory(VideoCategory category) =>
            new($"{category.LevelText} · {category.Path}", category, false);
    }
}
