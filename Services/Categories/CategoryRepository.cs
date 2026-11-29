using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShiJing.Model.Categories;
using ShiJing.Utils.Logger;

namespace ShiJing.Services.Categories
{
    /// <summary>
    /// 分类数据的 SQLite 访问层：负责建库建表与分类 / 视频分类关系的增删改查。
    /// 数据库文件默认位于 <c>%LOCALAPPDATA%\ShiJing\shijing.db</c>，
    /// 避免被构建过程清理输出目录时误删。
    /// </summary>
    public sealed class CategoryRepository
    {
        /// <summary>IN 查询单批最多绑定的参数数量，兼顾 SQLite 默认参数上限。</summary>
        private const int QueryBatchSize = 400;

        private readonly object _initializeLock = new();
        private readonly string _connectionString;
        private bool _initialized;

        public CategoryRepository(string? databasePath = null)
        {
            DatabasePath = string.IsNullOrWhiteSpace(databasePath)
                ? GetDefaultDatabasePath()
                : databasePath!;

            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                ForeignKeys = true,
                DefaultTimeout = 5,
            }.ToString();
        }

        /// <summary>当前数据库文件的完整路径。</summary>
        public string DatabasePath { get; }

        /// <summary>数据库默认位置：本地应用数据目录，随用户配置保留。</summary>
        public static string GetDefaultDatabasePath()
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShiJing");
            return Path.Combine(directory, "shijing.db");
        }

        /// <summary>
        /// 建库建表（幂等）。首次访问时创建数据库目录与表结构。
        /// </summary>
        public void EnsureCreated()
        {
            if (_initialized)
                return;

            lock (_initializeLock)
            {
                if (_initialized)
                    return;

                var directory = Path.GetDirectoryName(DatabasePath);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory!);

                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA journal_mode = WAL;

                    CREATE TABLE IF NOT EXISTS Categories
                    (
                        Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name        TEXT    NOT NULL,
                        ParentId    INTEGER NULL,
                        Level       INTEGER NOT NULL DEFAULT 1,
                        SortOrder   INTEGER NOT NULL DEFAULT 0,
                        Description TEXT    NOT NULL DEFAULT '',
                        Color       TEXT    NOT NULL DEFAULT '#2563EB',
                        CreatedAt   TEXT    NOT NULL
                    );

                    -- 旧版本按 Level 建的唯一索引不再适用于树结构，移除后按父分类 + 名称校验。
                    DROP INDEX IF EXISTS UX_Categories_Name_Level;

                    CREATE TABLE IF NOT EXISTS VideoCategories
                    (
                        VideoPath   TEXT    NOT NULL COLLATE NOCASE,
                        CategoryId  INTEGER NOT NULL,
                        AssignedAt  TEXT    NOT NULL,
                        PRIMARY KEY (VideoPath, CategoryId),
                        FOREIGN KEY (CategoryId) REFERENCES Categories (Id) ON DELETE CASCADE
                    );

                    CREATE INDEX IF NOT EXISTS IX_VideoCategories_CategoryId
                        ON VideoCategories (CategoryId);
                    """;
                command.ExecuteNonQuery();

                // 兼容旧数据库：老表没有 ParentId 列，运行时补充（SQLite 无法直接 ADD 外键，
                // 分类树的级联删除由 DeleteCategory 的递归 CTE 负责）。
                using (var columnCheck = connection.CreateCommand())
                {
                    columnCheck.CommandText =
                        "SELECT COUNT(*) FROM pragma_table_info('Categories') WHERE name = 'ParentId';";
                    if (Convert.ToInt32(columnCheck.ExecuteScalar()) == 0)
                    {
                        using var alter = connection.CreateCommand();
                        alter.CommandText = "ALTER TABLE Categories ADD COLUMN ParentId INTEGER NULL;";
                        alter.ExecuteNonQuery();
                    }
                }

                using (var indexCommand = connection.CreateCommand())
                {
                    indexCommand.CommandText = """
                        CREATE INDEX IF NOT EXISTS IX_Categories_ParentId
                            ON Categories (ParentId);
                        """;
                    indexCommand.ExecuteNonQuery();
                }

                try
                {
                    // 同一父分类下名称唯一；IFNULL 让一级分类（ParentId = NULL）也参与唯一约束。
                    using var uniqueIndex = connection.CreateCommand();
                    uniqueIndex.CommandText = """
                        CREATE UNIQUE INDEX IF NOT EXISTS UX_Categories_Parent_Name
                            ON Categories (IFNULL(ParentId, 0), Name COLLATE NOCASE);
                        """;
                    uniqueIndex.ExecuteNonQuery();
                }
                catch (SqliteException ex)
                {
                    // 旧数据里可能存在同名分类，迁移后无法建立唯一索引；
                    // 业务层仍会做名称重复校验，不阻断数据库初始化。
                    AppLogger.Warning($"分类唯一索引创建失败（可能存在历史重名数据）：{ex.Message}");
                }

                _initialized = true;
            }
        }

        /// <summary>
        /// 从数据库读取全部分类。层级由递归 CTE 根据 ParentId 计算，
        /// 因此分类级数没有限制；同时聚合每个分类已分配的视频数量。
        /// </summary>
        public IReadOnlyList<VideoCategory> GetCategories()
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH RECURSIVE CategoryTree(Id, Name, ParentId, Level, SortOrder, Description, Color) AS
                (
                    SELECT Id, Name, ParentId, 1, SortOrder, Description, Color
                    FROM Categories
                    WHERE ParentId IS NULL
                       OR ParentId NOT IN (SELECT Id FROM Categories)

                    UNION ALL

                    SELECT c.Id, c.Name, c.ParentId, t.Level + 1, c.SortOrder, c.Description, c.Color
                    FROM Categories c
                    JOIN CategoryTree t ON c.ParentId = t.Id
                    WHERE t.Level < 1000
                )
                SELECT t.Id,
                       t.Name,
                       t.ParentId,
                       t.Level,
                       t.SortOrder,
                       t.Description,
                       t.Color,
                       COUNT(v.VideoPath) AS VideoCount
                FROM CategoryTree t
                LEFT JOIN VideoCategories v ON v.CategoryId = t.Id
                GROUP BY t.Id
                ORDER BY t.Level, t.SortOrder, t.Name COLLATE NOCASE;
                """;

            var categories = new List<VideoCategory>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                categories.Add(new VideoCategory
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    ParentId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    Level = reader.GetInt32(3),
                    SortOrder = reader.GetInt32(4),
                    Description = reader.GetString(5),
                    Color = reader.GetString(6),
                    VideoCount = reader.GetInt32(7),
                });
            }

            return categories;
        }

        /// <summary>读取同一父分类下下一个可用的排序号（当前最大值 + 1）。</summary>
        public int GetNextSortOrder(long? parentId)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            if (parentId is null)
            {
                command.CommandText =
                    "SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Categories WHERE ParentId IS NULL;";
            }
            else
            {
                command.CommandText =
                    "SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM Categories WHERE ParentId = $parentId;";
                command.Parameters.AddWithValue("$parentId", parentId.Value);
            }

            return Convert.ToInt32(command.ExecuteScalar());
        }

        /// <summary>检查同一父分类下是否已存在同名分类（忽略大小写）。</summary>
        public bool NameExists(long? parentId, string name, long? excludeId = null)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM Categories
                WHERE Name = $name COLLATE NOCASE
                  AND ((ParentId IS NULL AND $parentId IS NULL) OR ParentId = $parentId)
                  AND ($excludeId IS NULL OR Id <> $excludeId);
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$parentId", (object?)parentId ?? DBNull.Value);
            command.Parameters.AddWithValue("$excludeId", (object?)excludeId ?? DBNull.Value);
            return Convert.ToInt32(command.ExecuteScalar()) > 0;
        }

        /// <summary>新增分类并返回主键。</summary>
        public long AddCategory(
            string name,
            long? parentId,
            int level,
            int sortOrder,
            string description,
            string color)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Categories (Name, ParentId, Level, SortOrder, Description, Color, CreatedAt)
                VALUES ($name, $parentId, $level, $sortOrder, $description, $color, $createdAt);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$parentId", (object?)parentId ?? DBNull.Value);
            command.Parameters.AddWithValue("$level", level);
            command.Parameters.AddWithValue("$sortOrder", sortOrder);
            command.Parameters.AddWithValue("$description", description);
            command.Parameters.AddWithValue("$color", color);
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.Now.ToString("O"));

            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>更新分类定义，返回是否命中记录。</summary>
        public bool UpdateCategory(VideoCategory category)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Categories
                SET Name = $name,
                    ParentId = $parentId,
                    Level = $level,
                    SortOrder = $sortOrder,
                    Description = $description,
                    Color = $color
                WHERE Id = $id;
                """;
            command.Parameters.AddWithValue("$id", category.Id);
            command.Parameters.AddWithValue("$name", category.Name);
            command.Parameters.AddWithValue("$parentId", (object?)category.ParentId ?? DBNull.Value);
            command.Parameters.AddWithValue("$level", category.Level);
            command.Parameters.AddWithValue("$sortOrder", category.SortOrder);
            command.Parameters.AddWithValue("$description", category.Description);
            command.Parameters.AddWithValue("$color", category.Color);
            return command.ExecuteNonQuery() > 0;
        }

        /// <summary>
        /// 删除分类及其全部子孙分类。视频分类关系通过外键级联删除，不会删除任何视频文件。
        /// </summary>
        public bool DeleteCategory(long categoryId)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH RECURSIVE Subtree(Id) AS
                (
                    SELECT Id FROM Categories WHERE Id = $id
                    UNION
                    SELECT c.Id FROM Categories c JOIN Subtree s ON c.ParentId = s.Id
                )
                DELETE FROM Categories WHERE Id IN (SELECT Id FROM Subtree);
                """;
            command.Parameters.AddWithValue("$id", categoryId);
            return command.ExecuteNonQuery() > 0;
        }

        /// <summary>
        /// 批量读取视频的分类分配关系，返回「文件路径 → 分类主键列表」。
        /// 路径比较忽略大小写；不存在的路径不会出现在结果中。
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<long>> GetAssignments(
            IEnumerable<string> videoPaths)
        {
            EnsureCreated();

            var result = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
            var paths = videoPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var batch in Chunk(paths, QueryBatchSize))
            {
                using var connection = OpenConnection();
                using var command = connection.CreateCommand();

                var placeholders = new string[batch.Count];
                for (var index = 0; index < batch.Count; index++)
                {
                    placeholders[index] = $"$path{index}";
                    command.Parameters.AddWithValue(placeholders[index], batch[index]);
                }

                command.CommandText =
                    $"SELECT VideoPath, CategoryId FROM VideoCategories " +
                    $"WHERE VideoPath COLLATE NOCASE IN ({string.Join(", ", placeholders)});";

                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var path = reader.GetString(0);
                    var categoryId = reader.GetInt64(1);
                    if (!result.TryGetValue(path, out var ids))
                    {
                        ids = new List<long>();
                        result[path] = ids;
                    }

                    ids.Add(categoryId);
                }
            }

            return result.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<long>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>分配或取消分配单个视频的一个分类。</summary>
        public void SetVideoCategory(string videoPath, long categoryId, bool assigned)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();

            if (assigned)
            {
                command.CommandText = """
                    INSERT OR IGNORE INTO VideoCategories (VideoPath, CategoryId, AssignedAt)
                    VALUES ($videoPath, $categoryId, $assignedAt);
                    """;
                command.Parameters.AddWithValue("$assignedAt", DateTimeOffset.Now.ToString("O"));
            }
            else
            {
                command.CommandText = """
                    DELETE FROM VideoCategories
                    WHERE VideoPath COLLATE NOCASE = $videoPath AND CategoryId = $categoryId;
                    """;
            }

            command.Parameters.AddWithValue("$videoPath", videoPath);
            command.Parameters.AddWithValue("$categoryId", categoryId);
            command.ExecuteNonQuery();
        }

        private SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(_connectionString);
            connection.Open();
            return connection;
        }

        private static IEnumerable<List<string>> Chunk(List<string> source, int size)
        {
            for (var offset = 0; offset < source.Count; offset += size)
                yield return source.GetRange(offset, Math.Min(size, source.Count - offset));
        }
    }
}
