namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 分类编辑器中「上级分类」下拉框的选项。
    /// </summary>
    public sealed class CategoryParentOption
    {
        public CategoryParentOption(VideoCategory? category, string title)
        {
            Category = category;
            Title = title;
        }

        /// <summary>父分类；null 表示作为一级分类。</summary>
        public VideoCategory? Category { get; }

        /// <summary>父分类主键；null 表示一级分类。</summary>
        public long? ParentId => Category?.Id;

        /// <summary>带层级缩进的下拉框显示文本。</summary>
        public string Title { get; }
    }
}
