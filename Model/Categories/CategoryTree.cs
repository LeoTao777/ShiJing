using System;
using System.Collections.Generic;
using System.Linq;

namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 分类树构建结果：根节点、前序遍历的扁平列表、主键索引。
    /// </summary>
    public sealed class CategoryTree
    {
        public CategoryTree(
            IReadOnlyList<VideoCategory> roots,
            IReadOnlyList<VideoCategory> flattened,
            IReadOnlyDictionary<long, VideoCategory> byId)
        {
            Roots = roots;
            Flattened = flattened;
            ById = byId;
        }

        /// <summary>一级分类集合（已按排序号排序）。</summary>
        public IReadOnlyList<VideoCategory> Roots { get; }

        /// <summary>树的前序遍历结果，可直接用于下拉框 / 视频筛选。</summary>
        public IReadOnlyList<VideoCategory> Flattened { get; }

        /// <summary>按主键索引的分类。</summary>
        public IReadOnlyDictionary<long, VideoCategory> ById { get; }

        /// <summary>取某个分类及其全部子孙分类的主键。</summary>
        public static IReadOnlyList<long> GetSubtreeIds(VideoCategory category)
        {
            var ids = new List<long>();
            var visited = new HashSet<long>();
            Visit(category, ids, visited);
            return ids;

            static void Visit(VideoCategory node, List<long> target, HashSet<long> visited)
            {
                if (!visited.Add(node.Id))
                    return;

                target.Add(node.Id);
                foreach (var child in node.Children)
                    Visit(child, target, visited);
            }
        }
    }

    /// <summary>
    /// 把数据库返回的扁平分类列表构建成任意层级的树，并计算层级、完整路径与树排序键。
    /// </summary>
    public static class CategoryTreeBuilder
    {
        public static CategoryTree Build(IEnumerable<VideoCategory> categories)
        {
            var byId = categories
                .GroupBy(category => category.Id)
                .ToDictionary(group => group.Key, group => group.First());

            // 先清理上一轮构建留下的子节点 / 父引用，避免重复挂载。
            foreach (var category in byId.Values)
            {
                category.Children.Clear();
                category.Parent = null;
            }

            foreach (var category in byId.Values)
            {
                if (category.ParentId is not long parentId)
                    continue;
                if (parentId == category.Id)
                    continue;
                if (!byId.TryGetValue(parentId, out var parent))
                    continue;

                category.Parent = parent;
                parent.Children.Add(category);
            }

            var roots = byId.Values
                .Where(category => category.Parent is null)
                .OrderBy(category => category.SortOrder)
                .ThenBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var flattened = new List<VideoCategory>(byId.Count);
            var visited = new HashSet<long>();

            void Visit(VideoCategory node, VideoCategory? parent, int level, string parentPath, string parentSortPath)
            {
                if (!visited.Add(node.Id))
                    return;

                node.Parent = parent;
                node.Level = level;
                node.Path = string.IsNullOrEmpty(parentPath)
                    ? node.Name
                    : $"{parentPath} / {node.Name}";
                node.SortPath = $"{parentSortPath}{node.SortOrder:D4}/";

                var orderedChildren = node.Children
                    .OrderBy(child => child.SortOrder)
                    .ThenBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (!orderedChildren.SequenceEqual(node.Children))
                {
                    node.Children.Clear();
                    foreach (var child in orderedChildren)
                        node.Children.Add(child);
                }

                flattened.Add(node);

                var descendantCount = 0;
                foreach (var child in orderedChildren)
                {
                    if (visited.Contains(child.Id))
                        continue;

                    Visit(child, node, level + 1, node.Path, node.SortPath);
                    descendantCount += 1 + child.DescendantCount;
                }

                node.DescendantCount = descendantCount;
            }

            foreach (var root in roots)
                Visit(root, null, 1, string.Empty, string.Empty);

            // 数据异常（如父子成环）时，把未访问到的节点作为根节点兜底展示，避免分类“消失”。
            foreach (var orphan in byId.Values.Where(category => !visited.Contains(category.Id)).ToList())
            {
                orphan.Parent = null;
                roots.Add(orphan);
                Visit(orphan, null, 1, string.Empty, string.Empty);
            }

            return new CategoryTree(roots, flattened, byId);
        }
    }
}
