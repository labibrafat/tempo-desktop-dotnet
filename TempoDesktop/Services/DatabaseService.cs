using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class DatabaseService
{
    public const int MaxRetryCount = 5;

    private readonly string _dbPath;
    private readonly string _connectionString;

    public DatabaseService(string? customDbPath = null)
    {
        if (!string.IsNullOrEmpty(customDbPath))
        {
            _dbPath = customDbPath;
            string? dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }
        else
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(appData);
            _dbPath = Path.Combine(appData, "tempo_queue.db");
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitDatabase();
    }

    private SqliteConnection GetConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitDatabase()
    {
        using var conn = GetConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                CREATE TABLE IF NOT EXISTS queued_plays (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    artist TEXT NOT NULL,
                    album TEXT,
                    duration_ms INTEGER DEFAULT 0,
                    listened_ms INTEGER DEFAULT 0,
                    source_app TEXT DEFAULT 'Desktop',
                    timestamp_utc INTEGER NOT NULL,
                    status TEXT DEFAULT 'queued',
                    retry_count INTEGER DEFAULT 0,
                    error_message TEXT,
                    created_at INTEGER NOT NULL,
                    thumbnail TEXT
                );
                CREATE INDEX IF NOT EXISTS idx_status_created ON queued_plays(status, created_at);
                CREATE INDEX IF NOT EXISTS idx_timestamp_utc ON queued_plays(timestamp_utc);
            ";
            cmd.ExecuteNonQuery();
        }

        // One-time cleanup: purge bloated base64 thumbnail blobs from legacy rows and reclaim disk space
        try
        {
            long hasThumbnails = 0;
            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT EXISTS(SELECT 1 FROM queued_plays WHERE thumbnail IS NOT NULL);";
                hasThumbnails = Convert.ToInt64(checkCmd.ExecuteScalar() ?? 0L);
            }

            if (hasThumbnails == 1)
            {
                using (var cleanCmd = conn.CreateCommand())
                {
                    cleanCmd.CommandText = "UPDATE queued_plays SET thumbnail = NULL WHERE thumbnail IS NOT NULL;";
                    cleanCmd.ExecuteNonQuery();
                }

                using (var vacuumCmd = conn.CreateCommand())
                {
                    vacuumCmd.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
                    vacuumCmd.ExecuteNonQuery();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DB] Thumbnail cleanup skipped: {ex.Message}");
        }
    }

    public long Enqueue(
        string title,
        string artist,
        string album = "",
        long durationMs = 0,
        long listenedMs = 0,
        string sourceApp = "Desktop",
        long? timestampUtc = null,
        string? thumbnail = null)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
            return -1;

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long tsUtc = timestampUtc ?? nowMs;

        using var conn = GetConnection();

        // Check deduplication (within 3 minutes = 180,000ms)
        using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = @"
                SELECT id FROM queued_plays
                WHERE title = @title COLLATE NOCASE AND artist = @artist COLLATE NOCASE
                  AND ABS(timestamp_utc - @ts) < 180000
                LIMIT 1;
            ";
            checkCmd.Parameters.AddWithValue("@title", title.Trim());
            checkCmd.Parameters.AddWithValue("@artist", artist.Trim());
            checkCmd.Parameters.AddWithValue("@ts", tsUtc);

            var existing = checkCmd.ExecuteScalar();
            if (existing != null)
                return -1;
        }

        // Insert (thumbnails are intentionally NOT persisted to avoid bloating the queue DB)
        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.CommandText = @"
                INSERT INTO queued_plays (
                    title, artist, album, duration_ms, listened_ms,
                    source_app, timestamp_utc, status, created_at, thumbnail
                ) VALUES (
                    @title, @artist, @album, @duration_ms, @listened_ms,
                    @source_app, @timestamp_utc, 'queued', @created_at, NULL
                );
                SELECT last_insert_rowid();
            ";
            insertCmd.Parameters.AddWithValue("@title", title.Trim());
            insertCmd.Parameters.AddWithValue("@artist", artist.Trim());
            insertCmd.Parameters.AddWithValue("@album", album?.Trim() ?? "");
            insertCmd.Parameters.AddWithValue("@duration_ms", Math.Max(0, durationMs));
            insertCmd.Parameters.AddWithValue("@listened_ms", Math.Max(0, listenedMs));
            insertCmd.Parameters.AddWithValue("@source_app", string.IsNullOrWhiteSpace(sourceApp) ? "Desktop" : sourceApp.Trim());
            insertCmd.Parameters.AddWithValue("@timestamp_utc", tsUtc);
            insertCmd.Parameters.AddWithValue("@created_at", nowMs);

            long rowId = (long)(insertCmd.ExecuteScalar() ?? -1L);
            return rowId;
        }
    }

    public List<PlayEntry> GetPending(int limit = 50, long minAgeMs = 0)
    {
        var list = new List<PlayEntry>();
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        if (minAgeMs > 0)
        {
            long maxCreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - minAgeMs;
            cmd.CommandText = @"
                SELECT id, title, artist, album, duration_ms, listened_ms, source_app, timestamp_utc, status, retry_count, error_message, created_at
                FROM queued_plays
                WHERE status = 'queued' AND created_at <= @maxCreatedAt
                ORDER BY timestamp_utc ASC
                LIMIT @limit;
            ";
            cmd.Parameters.AddWithValue("@maxCreatedAt", maxCreatedAt);
        }
        else
        {
            cmd.CommandText = @"
                SELECT id, title, artist, album, duration_ms, listened_ms, source_app, timestamp_utc, status, retry_count, error_message, created_at
                FROM queued_plays
                WHERE status = 'queued'
                ORDER BY timestamp_utc ASC
                LIMIT @limit;
            ";
        }
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadPlayEntry(reader));
        }
        return list;
    }

    public List<PlayEntry> GetRecentPlays(int limit = 50)
    {
        var list = new List<PlayEntry>();
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, title, artist, album, duration_ms, listened_ms, source_app, timestamp_utc, status, retry_count, error_message, created_at
            FROM queued_plays
            ORDER BY timestamp_utc DESC
            LIMIT @limit;
        ";
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadPlayEntry(reader));
        }
        return list;
    }

    public DetailedStats GetDetailedStats()
    {
        var stats = new DetailedStats();
        long startOfDayMs = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();

        using var conn = GetConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT COUNT(id), COALESCE(SUM(listened_ms), 0)
                FROM queued_plays;
            ";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                stats.TotalPlays = reader.GetInt64(0);
                stats.TotalListenMs = reader.GetInt64(1);
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT COUNT(id), COALESCE(SUM(listened_ms), 0)
                FROM queued_plays
                WHERE timestamp_utc >= @startOfDay;
            ";
            cmd.Parameters.AddWithValue("@startOfDay", startOfDayMs);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                stats.TodayPlays = reader.GetInt64(0);
                stats.TodayListenMs = reader.GetInt64(1);
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT artist, COUNT(id) AS cnt
                FROM queued_plays
                GROUP BY artist
                ORDER BY cnt DESC
                LIMIT 1;
            ";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                stats.TopArtist = reader.GetString(0);
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT source_app AS name, COUNT(id) AS count
                FROM queued_plays
                GROUP BY source_app
                ORDER BY count DESC;
            ";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                stats.Sources.Add(new SourceStat
                {
                    Name = reader.GetString(0),
                    Count = reader.GetInt64(1)
                });
            }
        }

        return stats;
    }

    public List<DailyScrobbleStat> Get7DayHistoryStats()
    {
        var result = new List<DailyScrobbleStat>();
        long cutoffMs = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds();

        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
                date(timestamp_utc / 1000, 'unixepoch', 'localtime') AS day,
                COUNT(*) AS scrobbles,
                COALESCE(SUM(listened_ms), 0) AS total_listen_ms
            FROM queued_plays
            WHERE timestamp_utc >= @cutoff
            GROUP BY day
            ORDER BY day ASC;
        ";
        cmd.Parameters.AddWithValue("@cutoff", cutoffMs);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new DailyScrobbleStat
            {
                Day = reader.GetString(0),
                Scrobbles = reader.GetInt32(1),
                Minutes = Math.Round(reader.GetInt64(2) / 60000.0, 1)
            });
        }
        return result;
    }

    public void MarkSynced(IEnumerable<long> playIds)
    {
        var ids = playIds.ToList();
        if (ids.Count == 0) return;

        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE queued_plays SET status = 'synced', error_message = NULL WHERE id = @id;";
        var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);

        foreach (long id in ids)
        {
            idParam.Value = id;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void MarkFailed(IEnumerable<long> playIds, string errorMessage, bool permanent = false)
    {
        var ids = playIds.ToList();
        if (ids.Count == 0) return;

        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            UPDATE queued_plays
            SET retry_count = retry_count + 1,
                error_message = @err,
                status = CASE WHEN @permanent = 1 OR retry_count + 1 >= @maxRetries THEN 'failed' ELSE status END
            WHERE id = @id;
        ";
        cmd.Parameters.AddWithValue("@err", errorMessage);
        cmd.Parameters.AddWithValue("@permanent", permanent ? 1 : 0);
        cmd.Parameters.AddWithValue("@maxRetries", MaxRetryCount);
        var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);

        foreach (long id in ids)
        {
            idParam.Value = id;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public int RetryFailedPlays()
    {
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE queued_plays
            SET status = 'queued', retry_count = 0, error_message = NULL
            WHERE status = 'failed';
        ";
        return cmd.ExecuteNonQuery();
    }

    public (int Pending, int Synced, int Failed) GetQueueCounts()
    {
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
                COALESCE(SUM(CASE WHEN status = 'queued' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN status = 'synced' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN status = 'failed' THEN 1 ELSE 0 END), 0)
            FROM queued_plays;
        ";
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
        }
        return (0, 0, 0);
    }

    public void CleanupOldSynced(int days = 14)
    {
        long cutoffMs = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeMilliseconds();
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM queued_plays WHERE status = 'synced' AND created_at < @cutoff;";
        cmd.Parameters.AddWithValue("@cutoff", cutoffMs);
        cmd.ExecuteNonQuery();
    }

    public bool DeletePlay(long id)
    {
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM queued_plays WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public int ClearAllHistory()
    {
        using var conn = GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM queued_plays;";
        return cmd.ExecuteNonQuery();
    }

    public int ExportToCsv(string filepath)
    {
        var plays = GetRecentPlays(10000);
        var sb = new StringBuilder();
        sb.AppendLine("ID,Title,Artist,Album,Duration (ms),Listened (ms),Source,Timestamp UTC,Status,Local Time");

        foreach (var p in plays)
        {
            sb.AppendLine($"{p.Id},{EscapeCsvCell(p.Title)},{EscapeCsvCell(p.Artist)},{EscapeCsvCell(p.Album)},{p.DurationMs},{p.ListenedMs},{EscapeCsvCell(p.SourceApp)},{p.TimestampUtc},{EscapeCsvCell(p.Status)},{EscapeCsvCell(p.FormattedTime)}");
        }

        File.WriteAllText(filepath, sb.ToString(), Encoding.UTF8);
        return plays.Count;
    }

    internal static string EscapeCsvCell(string? value)
    {
        string s = value ?? "";
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            s = "'" + s;
        }
        return $"\"{s.Replace("\"", "\"\"")}\"";
    }

    public int ExportToJson(string filepath)
    {
        var plays = GetRecentPlays(10000);
        var payload = new
        {
            exported_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            count = plays.Count,
            plays = plays
        };
        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filepath, json, Encoding.UTF8);
        return plays.Count;
    }

    private static PlayEntry ReadPlayEntry(SqliteDataReader reader)
    {
        return new PlayEntry
        {
            Id = reader.GetInt64(0),
            Title = reader.GetString(1),
            Artist = reader.GetString(2),
            Album = reader.IsDBNull(3) ? "" : reader.GetString(3),
            DurationMs = reader.GetInt64(4),
            ListenedMs = reader.GetInt64(5),
            SourceApp = reader.IsDBNull(6) ? "Desktop" : reader.GetString(6),
            TimestampUtc = reader.GetInt64(7),
            Status = reader.IsDBNull(8) ? "queued" : reader.GetString(8),
            RetryCount = reader.GetInt32(9),
            ErrorMessage = reader.IsDBNull(10) ? null : reader.GetString(10),
            CreatedAt = reader.GetInt64(11),
            Thumbnail = null
        };
    }
}
