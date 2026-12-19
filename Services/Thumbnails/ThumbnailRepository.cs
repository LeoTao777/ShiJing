using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShiJing.Services.Categories;

namespace ShiJing.Services.Thumbnails
{
    /// <summary>
    /// 视频关键截图（用户自选缩略图）绑定的 SQLite 访问层。
    /// 与分类数据共用 <c>%LOCALAPPDATA%\ShiJing\shijing.db</c>，
    /// 表结构由本类按幂等方式创建：
    ///
    /// <code>
    /// VideoThumbnails
    /// (
    ///     VideoPath     TEXT NOT NULL COLLATE NOCASE PRIMARY KEY,
    ///     ThumbnailPath TEXT NOT NULL,
    ///     UpdatedAt     TEXT NOT NULL
    /// )
    /// </code>
    ///
    /// 同一视频只保留一条绑定记录；路径比较沿用 Windows 习惯，忽略大小写。
    /// </summary>
    public sealed class ThumbnailRepository
    {
        /// <summary>IN 查询单批最多绑定的参数数量，兼顾 SQLite 默认参数上限。</summary>
        private const int QueryBatchSize = 400;

        private readonly object _initializeLock = new();
        private readonly string _connectionString;
        private bool _initialized;

        public ThumbnailRepository(string? databasePath = null)
        {
            DatabasePath = string.IsNullOrWhiteSpace(databasePath)
                ? CategoryRepository.GetDefaultDatabasePath()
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

        /// <summary>建库建表（幂等）。首次访问时创建数据库目录与缩略图绑定表。</summary>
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
                    CREATE TABLE IF NOT EXISTS VideoThumbnails
                    (
                        VideoPath     TEXT NOT NULL COLLATE NOCASE PRIMARY KEY,
                        ThumbnailPath TEXT NOT NULL,
                        UpdatedAt     TEXT NOT NULL
                    );
                    """;
                command.ExecuteNonQuery();

                _initialized = true;
            }
        }

        /// <summary>读取单个视频绑定的缩略图路径；未绑定时返回 null。</summary>
        public string? GetThumbnailPath(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return null;

            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT ThumbnailPath
                FROM VideoThumbnails
                WHERE VideoPath COLLATE NOCASE = $videoPath
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$videoPath", videoPath);

            return command.ExecuteScalar() as string;
        }

        /// <summary>
        /// 批量读取视频缩略图绑定，返回「视频路径 → 缩略图路径」。
        /// </summary>
        public IReadOnlyDictionary<string, string> GetAssignments(IEnumerable<string> videoPaths)
        {
            EnsureCreated();

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
                    "SELECT VideoPath, ThumbnailPath FROM VideoThumbnails " +
                    $"WHERE VideoPath COLLATE NOCASE IN ({string.Join(", ", placeholders)});";

                using var reader = command.ExecuteReader();
                while (reader.Read())
                    result[reader.GetString(0)] = reader.GetString(1);
            }

            return result;
        }

        /// <summary>新增或覆盖一个视频的缩略图绑定。</summary>
        public void SetThumbnailPath(string videoPath, string thumbnailPath)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO VideoThumbnails (VideoPath, ThumbnailPath, UpdatedAt)
                VALUES ($videoPath, $thumbnailPath, $updatedAt)
                ON CONFLICT(VideoPath) DO UPDATE SET
                    ThumbnailPath = excluded.ThumbnailPath,
                    UpdatedAt     = excluded.UpdatedAt;
                """;
            command.Parameters.AddWithValue("$videoPath", videoPath);
            command.Parameters.AddWithValue("$thumbnailPath", thumbnailPath);
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.Now.ToString("O"));
            command.ExecuteNonQuery();
        }

        /// <summary>删除一个视频的缩略图绑定，返回是否命中记录。</summary>
        public bool RemoveThumbnailPath(string videoPath)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM VideoThumbnails
                WHERE VideoPath COLLATE NOCASE = $videoPath;
                """;
            command.Parameters.AddWithValue("$videoPath", videoPath);
            return command.ExecuteNonQuery() > 0;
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
