using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShiJing.Model.Video;
using ShiJing.Services.Categories;

namespace ShiJing.Services.Snapshots
{
    /// <summary>
    /// 视频截图（多张）的 SQLite 访问层。
    /// 与分类 / 缩略图绑定共用 <c>%LOCALAPPDATA%\ShiJing\shijing.db</c>，
    /// 表结构由本类按幂等方式创建：
    ///
    /// <code>
    /// VideoSnapshots
    /// (
    ///     Id         INTEGER PRIMARY KEY AUTOINCREMENT,
    ///     VideoPath  TEXT    NOT NULL COLLATE NOCASE,
    ///     FilePath   TEXT    NOT NULL,
    ///     PositionMs INTEGER NOT NULL DEFAULT 0,
    ///     Width      INTEGER NOT NULL DEFAULT 0,
    ///     Height     INTEGER NOT NULL DEFAULT 0,
    ///     Source     TEXT    NOT NULL DEFAULT 'frame',
    ///     CreatedAt  TEXT    NOT NULL,
    ///     UNIQUE (VideoPath, FilePath)
    /// )
    /// </code>
    ///
    /// 一个视频可以保存任意多张截图；(VideoPath, FilePath) 唯一，
    /// 同一时间点重复抓取会更新原记录而不是新增重复行。
    /// </summary>
    public sealed class SnapshotRepository
    {
        /// <summary>IN 查询单批最多的参数数量，兼顾 SQLite 默认参数上限。</summary>
        private const int QueryBatchSize = 400;

        private const string SelectColumns =
            "Id, VideoPath, FilePath, PositionMs, Width, Height, Source, CreatedAt";

        private readonly object _initializeLock = new();
        private readonly string _connectionString;
        private bool _initialized;

        public SnapshotRepository(string? databasePath = null)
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

        /// <summary>建库建表（幂等）。首次访问时创建数据库目录与截图表。</summary>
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
                    CREATE TABLE IF NOT EXISTS VideoSnapshots
                    (
                        Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                        VideoPath  TEXT    NOT NULL COLLATE NOCASE,
                        FilePath   TEXT    NOT NULL,
                        PositionMs INTEGER NOT NULL DEFAULT 0,
                        Width      INTEGER NOT NULL DEFAULT 0,
                        Height     INTEGER NOT NULL DEFAULT 0,
                        Source     TEXT    NOT NULL DEFAULT 'frame',
                        CreatedAt  TEXT    NOT NULL,
                        UNIQUE (VideoPath, FilePath)
                    );

                    CREATE INDEX IF NOT EXISTS IX_VideoSnapshots_VideoPath
                        ON VideoSnapshots (VideoPath COLLATE NOCASE);
                    """;
                command.ExecuteNonQuery();

                _initialized = true;
            }
        }

        /// <summary>
        /// 新增或覆盖一条截图记录，返回记录主键。
        /// 同一视频的同一截图文件（例如同一时间点重复抓帧）会更新原记录。
        /// </summary>
        public long Add(VideoSnapshot snapshot)
        {
            if (snapshot is null)
                throw new ArgumentNullException(nameof(snapshot));

            EnsureCreated();

            using var connection = OpenConnection();

            using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO VideoSnapshots (VideoPath, FilePath, PositionMs, Width, Height, Source, CreatedAt)
                    VALUES ($videoPath, $filePath, $positionMs, $width, $height, $source, $createdAt)
                    ON CONFLICT(VideoPath, FilePath) DO UPDATE SET
                        PositionMs = excluded.PositionMs,
                        Width      = excluded.Width,
                        Height     = excluded.Height,
                        Source     = excluded.Source,
                        CreatedAt  = excluded.CreatedAt;
                    """;
                insert.Parameters.AddWithValue("$videoPath", snapshot.VideoPath);
                insert.Parameters.AddWithValue("$filePath", snapshot.FilePath);
                insert.Parameters.AddWithValue("$positionMs", snapshot.PositionMs);
                insert.Parameters.AddWithValue("$width", snapshot.Width);
                insert.Parameters.AddWithValue("$height", snapshot.Height);
                insert.Parameters.AddWithValue("$source", string.IsNullOrWhiteSpace(snapshot.Source) ? "frame" : snapshot.Source);
                insert.Parameters.AddWithValue("$createdAt", snapshot.CreatedAt == default
                    ? DateTimeOffset.Now.ToString("O")
                    : snapshot.CreatedAt.ToString("O"));
                insert.ExecuteNonQuery();
            }

            using var select = connection.CreateCommand();
            select.CommandText = """
                SELECT Id
                FROM VideoSnapshots
                WHERE VideoPath COLLATE NOCASE = $videoPath
                  AND FilePath COLLATE NOCASE = $filePath
                LIMIT 1;
                """;
            select.Parameters.AddWithValue("$videoPath", snapshot.VideoPath);
            select.Parameters.AddWithValue("$filePath", snapshot.FilePath);

            var result = select.ExecuteScalar();
            return result is long id ? id : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }

        /// <summary>读取一个视频的全部截图，按截取时间点升序排列。</summary>
        public IReadOnlyList<VideoSnapshot> GetByVideo(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return Array.Empty<VideoSnapshot>();

            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SelectColumns}
                FROM VideoSnapshots
                WHERE VideoPath COLLATE NOCASE = $videoPath
                ORDER BY PositionMs, Id;
                """;
            command.Parameters.AddWithValue("$videoPath", videoPath);

            var result = new List<VideoSnapshot>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                result.Add(Map(reader));

            return result;
        }

        /// <summary>读取一个视频的截图数量。</summary>
        public int GetCount(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return 0;

            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM VideoSnapshots
                WHERE VideoPath COLLATE NOCASE = $videoPath;
                """;
            command.Parameters.AddWithValue("$videoPath", videoPath);

            var result = command.ExecuteScalar();
            return result is null or DBNull ? 0 : Convert.ToInt32(result, CultureInfo.InvariantCulture);
        }

        /// <summary>批量读取视频截图数量，返回「视频路径 → 数量」（没有截图的视频不出现在结果中）。</summary>
        public IReadOnlyDictionary<string, int> GetCounts(IEnumerable<string> videoPaths)
        {
            EnsureCreated();

            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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
                    "SELECT VideoPath, COUNT(*) FROM VideoSnapshots " +
                    $"WHERE VideoPath COLLATE NOCASE IN ({string.Join(", ", placeholders)}) " +
                    "GROUP BY VideoPath;";

                using var reader = command.ExecuteReader();
                while (reader.Read())
                    result[reader.GetString(0)] = reader.GetInt32(1);
            }

            return result;
        }

        /// <summary>删除一条截图记录，返回是否命中记录（不删除磁盘文件）。</summary>
        public bool Delete(long id)
        {
            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM VideoSnapshots WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery() > 0;
        }

        /// <summary>删除一个视频的全部截图记录，返回删除条数（不删除磁盘文件）。</summary>
        public int DeleteByVideo(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath))
                return 0;

            EnsureCreated();

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM VideoSnapshots WHERE VideoPath COLLATE NOCASE = $videoPath;";
            command.Parameters.AddWithValue("$videoPath", videoPath);
            return command.ExecuteNonQuery();
        }

        private static VideoSnapshot Map(SqliteDataReader reader)
        {
            var createdAtText = reader.GetString(7);
            if (!DateTimeOffset.TryParse(createdAtText, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var createdAt))
            {
                createdAt = default;
            }

            return new VideoSnapshot
            {
                Id = reader.GetInt64(0),
                VideoPath = reader.GetString(1),
                FilePath = reader.GetString(2),
                PositionMs = reader.GetInt64(3),
                Width = reader.GetInt32(4),
                Height = reader.GetInt32(5),
                Source = reader.IsDBNull(6) ? "frame" : reader.GetString(6),
                CreatedAt = createdAt,
            };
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
