using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShiJing.Model.Categories;

namespace ShiJing.Services.Categories
{
    /// <summary>
    /// 视频分类业务入口（单例）。所有分类读取都直接访问数据库，保证多页面看到同一份数据；
    /// 分类定义或视频分配发生变化时通过事件通知界面刷新。
    /// </summary>
    public sealed class CategoryService
    {
        private static readonly string[] DefaultColors =
        {
            "#2563EB", "#16A34A", "#F59E0B", "#EF4444",
            "#8B5CF6", "#EC4899", "#06B6D4", "#64748B",
        };

        private readonly CategoryRepository _repository = new();

        private CategoryService()
        {
        }

        public static CategoryService Instance { get; } = new();

        /// <summary>分类定义发生变化（新增 / 修改 / 删除分类）。</summary>
        public event EventHandler? CategoriesChanged;

        /// <summary>某个视频的分类分配关系发生变化。</summary>
        public event EventHandler<VideoCategoryAssignmentEventArgs>? VideoCategoriesChanged;

        /// <summary>SQLite 数据库文件路径。</summary>
        public string DatabasePath => _repository.DatabasePath;

        /// <summary>应用启动时调用一次，创建数据库与表结构。</summary>
        public void Initialize() => _repository.EnsureCreated();

        /// <summary>每次调用都从数据库重新读取分类，不做进程内缓存。</summary>
        public IReadOnlyList<VideoCategory> GetCategories() => _repository.GetCategories();

        /// <summary>
        /// 从数据库读取并构建分类树。分类级数没有限制，层级、完整路径与排序键由树结构计算。
        /// </summary>
        public CategoryTree GetTree() => CategoryTreeBuilder.Build(_repository.GetCategories());

        /// <summary>
        /// 新增分类。parentId 为 null 时创建一级分类，否则创建为指定分类的子分类。
        /// 同一父分类下名称重复时抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        public VideoCategory CreateCategory(
            string name,
            long? parentId = null,
            string? description = null,
            string? color = null)
        {
            var normalizedName = NormalizeName(name);
            var normalizedColor = NormalizeColor(color);
            var tree = GetTree();

            VideoCategory? parent = null;
            if (parentId is long value)
            {
                if (!tree.ById.TryGetValue(value, out parent))
                    throw new InvalidOperationException("上级分类已不存在，请刷新后重试。");
            }

            if (_repository.NameExists(parentId, normalizedName))
                throw new InvalidOperationException("同一上级分类下已存在同名分类，请换一个名称。");

            var level = parent?.Level + 1 ?? 1;
            var sortOrder = _repository.GetNextSortOrder(parentId);

            try
            {
                var id = _repository.AddCategory(
                    normalizedName,
                    parentId,
                    level,
                    sortOrder,
                    description?.Trim() ?? string.Empty,
                    normalizedColor);

                CategoriesChanged?.Invoke(this, EventArgs.Empty);

                return new VideoCategory
                {
                    Id = id,
                    Name = normalizedName,
                    ParentId = parentId,
                    Level = level,
                    SortOrder = sortOrder,
                    Description = description?.Trim() ?? string.Empty,
                    Color = normalizedColor,
                };
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new InvalidOperationException("同一上级分类下已存在同名分类，请换一个名称。", ex);
            }
        }

        /// <summary>
        /// 保存分类定义（含移动到其他父分类）。
        /// 不能把分类移动到自身或其子孙分类下；同一父分类下名称重复时抛出异常。
        /// </summary>
        public void UpdateCategory(VideoCategory category)
        {
            if (category is null)
                throw new ArgumentNullException(nameof(category));

            var normalized = category.Clone();
            normalized.Name = NormalizeName(category.Name);
            normalized.ParentId = category.ParentId;
            normalized.SortOrder = Math.Clamp(category.SortOrder, 0, 9999);
            normalized.Description = category.Description?.Trim() ?? string.Empty;
            normalized.Color = NormalizeColor(category.Color);

            var tree = GetTree();
            if (!tree.ById.TryGetValue(category.Id, out var current))
                throw new InvalidOperationException("分类已不存在，请刷新后重试。");

            VideoCategory? parent = null;
            if (normalized.ParentId is long parentId)
            {
                if (!tree.ById.TryGetValue(parentId, out parent))
                    throw new InvalidOperationException("上级分类已不存在，请刷新后重试。");

                // 沿父链向上查找，禁止把分类移动到自身或自己的子孙分类下。
                for (var cursor = parent; cursor is not null; cursor = cursor.Parent)
                {
                    if (cursor.Id == current.Id)
                        throw new InvalidOperationException("不能把分类移动到自身或其子分类下。");
                }
            }

            if (_repository.NameExists(normalized.ParentId, normalized.Name, category.Id))
                throw new InvalidOperationException("同一上级分类下已存在同名分类，请换一个名称。");

            normalized.Level = parent?.Level + 1 ?? 1;

            try
            {
                if (!_repository.UpdateCategory(normalized))
                    throw new InvalidOperationException("分类已不存在，请刷新后重试。");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new InvalidOperationException("同一上级分类下已存在同名分类，请换一个名称。", ex);
            }

            CategoriesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>删除分类及其全部子孙分类，并级联删除视频分配关系。</summary>
        public bool DeleteCategory(long categoryId)
        {
            var deleted = _repository.DeleteCategory(categoryId);
            if (deleted)
                CategoriesChanged?.Invoke(this, EventArgs.Empty);
            return deleted;
        }

        /// <summary>批量读取视频分类分配关系（文件路径 → 分类主键）。</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<long>> GetAssignments(IEnumerable<string> videoPaths) =>
            _repository.GetAssignments(videoPaths);

        /// <summary>分配或取消分配视频的一个分类，并通知所有关注分类的页面。</summary>
        public void SetVideoCategory(string videoPath, long categoryId, bool assigned)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return;

            _repository.SetVideoCategory(videoPath, categoryId, assigned);
            VideoCategoriesChanged?.Invoke(
                this,
                new VideoCategoryAssignmentEventArgs(videoPath, categoryId, assigned));
        }

        /// <summary>默认分类颜色，供分类页颜色选择使用。</summary>
        public static IReadOnlyList<string> AvailableColors => DefaultColors;

        private static string NormalizeName(string? name)
        {
            var normalized = name?.Trim();
            if (string.IsNullOrWhiteSpace(normalized))
                throw new InvalidOperationException("分类名称不能为空。");
            if (normalized.Length > 50)
                throw new InvalidOperationException("分类名称不能超过 50 个字符。");
            return normalized;
        }

        private static string NormalizeColor(string? color)
        {
            var normalized = color?.Trim();
            if (string.IsNullOrWhiteSpace(normalized) || normalized.Length != 7 || !normalized.StartsWith('#'))
                return DefaultColors[0];
            return normalized;
        }
    }

    /// <summary>视频分类分配变化的事件参数。</summary>
    public sealed class VideoCategoryAssignmentEventArgs : EventArgs
    {
        public VideoCategoryAssignmentEventArgs(string videoPath, long categoryId, bool assigned)
        {
            VideoPath = videoPath;
            CategoryId = categoryId;
            Assigned = assigned;
        }

        public string VideoPath { get; }

        public long CategoryId { get; }

        public bool Assigned { get; }
    }
}
