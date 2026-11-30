using System.Globalization;
using Microsoft.Data.Sqlite;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// SQLite persistence for usage. Time is bucketed per (local day, minute, app) and accumulated, so a
/// year of history stays a few megabytes instead of millions of raw samples. Writes are batched by
/// the tracker; every query is served from the same connection behind one lock (single writer).
/// </summary>
internal sealed class UsageRepository : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();
    private volatile bool _disposed;

    /// <param name="path">Database file path.</param>
    /// <param name="pooling">Tests disable pooling so the temp file can be deleted right after Dispose.</param>
    internal UsageRepository(string path, bool pooling = true)
    {
        AppPaths.EnsureCreated();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = pooling,
            Cache = SqliteCacheMode.Private,
        };

        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();

        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA synchronous=NORMAL;");
        Execute("PRAGMA busy_timeout=4000;");
        Execute("PRAGMA temp_store=MEMORY;");
        EnsureSchema();
    }

    private void Execute(string sql)
    {
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    private void EnsureSchema()
    {
        Execute("""
                CREATE TABLE IF NOT EXISTS meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS usage_slice (
                    day    TEXT    NOT NULL,
                    minute INTEGER NOT NULL,
                    app_key TEXT   NOT NULL,
                    seconds REAL   NOT NULL,
                    PRIMARY KEY (day, minute, app_key)
                ) WITHOUT ROWID;

                CREATE INDEX IF NOT EXISTS idx_slice_app ON usage_slice (app_key, day);

                CREATE TABLE IF NOT EXISTS app_registry (
                    app_key       TEXT PRIMARY KEY,
                    display_name  TEXT NOT NULL,
                    exe_path      TEXT,
                    category      INTEGER NOT NULL DEFAULT 9,
                    first_seen_utc TEXT NOT NULL,
                    last_seen_utc  TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS usage_event (
                    id      INTEGER PRIMARY KEY AUTOINCREMENT,
                    day     TEXT NOT NULL,
                    ts_utc  TEXT NOT NULL,
                    kind    INTEGER NOT NULL,
                    app_key TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_event_day ON usage_event (day, kind);

                CREATE TABLE IF NOT EXISTS focus_session (
                    id             INTEGER PRIMARY KEY AUTOINCREMENT,
                    day            TEXT NOT NULL,
                    start_utc      TEXT NOT NULL,
                    end_utc        TEXT,
                    planned_minutes INTEGER NOT NULL,
                    actual_minutes REAL NOT NULL DEFAULT 0,
                    completed      INTEGER NOT NULL DEFAULT 0,
                    label          TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_focus_day ON focus_session (day);
                """);
    }

    internal static string DayKey(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static DateOnly ParseDay(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- writes

    /// <summary>Adds seconds into the (day, minute, app) bucket. Batched by the caller in one transaction.</summary>
    internal void AddSlices(IReadOnlyList<UsageSlice> slices)
    {
        if (_disposed || slices.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            using SqliteCommand command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                                  INSERT INTO usage_slice (day, minute, app_key, seconds)
                                  VALUES ($day, $minute, $app, $seconds)
                                  ON CONFLICT (day, minute, app_key) DO UPDATE SET seconds = seconds + $seconds;
                                  """;
            SqliteParameter dayParam = command.Parameters.Add("$day", SqliteType.Text);
            SqliteParameter minuteParam = command.Parameters.Add("$minute", SqliteType.Integer);
            SqliteParameter appParam = command.Parameters.Add("$app", SqliteType.Text);
            SqliteParameter secondsParam = command.Parameters.Add("$seconds", SqliteType.Real);
            command.Prepare();

            foreach (UsageSlice slice in slices)
            {
                dayParam.Value = DayKey(slice.Day);
                minuteParam.Value = slice.MinuteOfDay;
                appParam.Value = slice.AppKey;
                secondsParam.Value = slice.Seconds;
                _ = command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    internal void UpsertApp(AppRecord record)
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  INSERT INTO app_registry (app_key, display_name, exe_path, category, first_seen_utc, last_seen_utc)
                                  VALUES ($key, $name, $path, $category, $first, $last)
                                  ON CONFLICT (app_key) DO UPDATE SET
                                      display_name = excluded.display_name,
                                      exe_path = excluded.exe_path,
                                      category = excluded.category,
                                      last_seen_utc = excluded.last_seen_utc;
                                  """;
            command.Parameters.AddWithValue("$key", record.AppKey);
            command.Parameters.AddWithValue("$name", record.DisplayName);
            command.Parameters.AddWithValue("$path", (object?)record.ExePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$category", (int)record.AutoCategory);
            command.Parameters.AddWithValue("$first", record.FirstSeenUtc.ToString("O"));
            command.Parameters.AddWithValue("$last", record.LastSeenUtc.ToString("O"));
            _ = command.ExecuteNonQuery();
        }
    }

    internal void RecordEvent(UsageEventKind kind, DateTime localTime, string? appKey = null)
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "INSERT INTO usage_event (day, ts_utc, kind, app_key) VALUES ($day, $ts, $kind, $app);";
            command.Parameters.AddWithValue("$day", DayKey(DateOnly.FromDateTime(localTime)));
            command.Parameters.AddWithValue("$ts", localTime.ToUniversalTime().ToString("O"));
            command.Parameters.AddWithValue("$kind", (int)kind);
            command.Parameters.AddWithValue("$app", (object?)appKey ?? DBNull.Value);
            _ = command.ExecuteNonQuery();
        }
    }

    internal void AddFocusSession(FocusSession session)
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  INSERT INTO focus_session (day, start_utc, end_utc, planned_minutes, actual_minutes, completed, label)
                                  VALUES ($day, $start, $end, $planned, $actual, $completed, $label);
                                  """;
            command.Parameters.AddWithValue("$day", DayKey(DateOnly.FromDateTime(session.StartUtc.ToLocalTime())));
            command.Parameters.AddWithValue("$start", session.StartUtc.ToString("O"));
            command.Parameters.AddWithValue("$end", (object?)session.EndUtc?.ToString("O") ?? DBNull.Value);
            command.Parameters.AddWithValue("$planned", session.PlannedMinutes);
            command.Parameters.AddWithValue("$actual", session.ActualMinutes);
            command.Parameters.AddWithValue("$completed", session.Completed ? 1 : 0);
            command.Parameters.AddWithValue("$label", (object?)session.Label ?? DBNull.Value);
            _ = command.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------------- reads

    /// <summary>Full app registry (display name, path, auto category) keyed by app key.</summary>
    internal Dictionary<string, AppRecord> LoadApps()
    {
        if (_disposed)
        {
            return new Dictionary<string, AppRecord>(StringComparer.Ordinal);
        }

        lock (_gate)
        {
            var result = new Dictionary<string, AppRecord>(StringComparer.Ordinal);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT app_key, display_name, exe_path, category, first_seen_utc, last_seen_utc FROM app_registry;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var record = new AppRecord
                {
                    AppKey = reader.GetString(0),
                    DisplayName = reader.GetString(1),
                    ExePath = reader.IsDBNull(2) ? null : reader.GetString(2),
                    AutoCategory = (AppCategory)reader.GetInt32(3),
                    FirstSeenUtc = DateTime.TryParse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime first) ? first : DateTime.UtcNow,
                    LastSeenUtc = DateTime.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime last) ? last : DateTime.UtcNow,
                };
                result[record.AppKey] = record;
            }

            return result;
        }
    }

    /// <summary>Seconds per app key across [from, to].</summary>
    internal Dictionary<string, double> SecondsByApp(DateOnly from, DateOnly to)
    {
        if (_disposed)
        {
            return new Dictionary<string, double>(StringComparer.Ordinal);
        }

        lock (_gate)
        {
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT app_key, SUM(seconds) FROM usage_slice WHERE day BETWEEN $from AND $to GROUP BY app_key;";
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                result[reader.GetString(0)] = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
            }

            return result;
        }
    }

    /// <summary>Seconds per (day, app) across [from, to].</summary>
    internal Dictionary<(DateOnly Day, string AppKey), double> SecondsByDayApp(DateOnly from, DateOnly to)
    {
        if (_disposed)
        {
            return new Dictionary<(DateOnly, string), double>();
        }

        lock (_gate)
        {
            var result = new Dictionary<(DateOnly, string), double>();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT day, app_key, SUM(seconds) FROM usage_slice WHERE day BETWEEN $from AND $to GROUP BY day, app_key;";
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                result[(ParseDay(reader.GetString(0)), reader.GetString(1))] = reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
            }

            return result;
        }
    }

    /// <summary>Total seconds per day across [from, to] (missing days are 0).</summary>
    internal double[] SecondsPerDay(DateOnly from, DateOnly to)
    {
        int count = to.DayNumber - from.DayNumber + 1;
        var result = new double[Math.Max(count, 0)];
        if (_disposed)
        {
            return result;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT day, SUM(seconds) FROM usage_slice WHERE day BETWEEN $from AND $to GROUP BY day;";
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                DateOnly day = ParseDay(reader.GetString(0));
                int index = day.DayNumber - from.DayNumber;
                if (index >= 0 && index < result.Length)
                {
                    result[index] = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
                }
            }
        }

        return result;
    }

    /// <summary>Seconds per (hour, app) for one day — the stacked timeline source.</summary>
    internal List<(int Hour, string AppKey, double Seconds)> HourlyByApp(DateOnly day)
    {
        if (_disposed)
        {
            return [];
        }

        lock (_gate)
        {
            var result = new List<(int, string, double)>();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  SELECT minute / 60 AS hour, app_key, SUM(seconds)
                                  FROM usage_slice
                                  WHERE day = $day
                                  GROUP BY hour, app_key;
                                  """;
            command.Parameters.AddWithValue("$day", DayKey(day));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add((reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? 0 : reader.GetDouble(2)));
            }

            return result;
        }
    }

    /// <summary>Seconds per (day, hour) across a range — weekly heatmap source.</summary>
    internal Dictionary<(DateOnly Day, int Hour), double> HourlyByDay(DateOnly from, DateOnly to)
    {
        if (_disposed)
        {
            return new Dictionary<(DateOnly, int), double>();
        }

        lock (_gate)
        {
            var result = new Dictionary<(DateOnly, int), double>();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  SELECT day, minute / 60 AS hour, SUM(seconds)
                                  FROM usage_slice
                                  WHERE day BETWEEN $from AND $to
                                  GROUP BY day, hour;
                                  """;
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                result[(ParseDay(reader.GetString(0)), reader.GetInt32(1))] =
                    reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
            }

            return result;
        }
    }

    internal int[] UnlockCountsPerDay(DateOnly from, DateOnly to)
    {
        int count = to.DayNumber - from.DayNumber + 1;
        var result = new int[Math.Max(count, 0)];
        if (_disposed)
        {
            return result;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  SELECT day, COUNT(*) FROM usage_event
                                  WHERE kind = $kind AND day BETWEEN $from AND $to
                                  GROUP BY day;
                                  """;
            command.Parameters.AddWithValue("$kind", (int)UsageEventKind.Unlock);
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                DateOnly day = ParseDay(reader.GetString(0));
                int index = day.DayNumber - from.DayNumber;
                if (index >= 0 && index < result.Length)
                {
                    result[index] = reader.GetInt32(1);
                }
            }
        }

        return result;
    }

    internal int UnlockCount(DateOnly day)
    {
        if (_disposed)
        {
            return 0;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM usage_event WHERE kind = $kind AND day = $day;";
            command.Parameters.AddWithValue("$kind", (int)UsageEventKind.Unlock);
            command.Parameters.AddWithValue("$day", DayKey(day));
            return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        }
    }

    internal int EventCount(DateOnly from, DateOnly to, UsageEventKind kind)
    {
        if (_disposed)
        {
            return 0;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM usage_event WHERE kind = $kind AND day BETWEEN $from AND $to;";
            command.Parameters.AddWithValue("$kind", (int)kind);
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        }
    }

    internal double FocusMinutes(DateOnly from, DateOnly to)
    {
        if (_disposed)
        {
            return 0;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText =
                "SELECT COALESCE(SUM(actual_minutes), 0) FROM focus_session WHERE day BETWEEN $from AND $to;";
            command.Parameters.AddWithValue("$from", DayKey(from));
            command.Parameters.AddWithValue("$to", DayKey(to));
            return Convert.ToDouble(command.ExecuteScalar() ?? 0d, CultureInfo.InvariantCulture);
        }
    }

    internal IReadOnlyList<FocusSession> RecentFocusSessions(int limit)
    {
        if (_disposed)
        {
            return [];
        }

        lock (_gate)
        {
            var result = new List<FocusSession>();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = """
                                  SELECT id, start_utc, end_utc, planned_minutes, actual_minutes, completed, label
                                  FROM focus_session
                                  ORDER BY start_utc DESC
                                  LIMIT $limit;
                                  """;
            command.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new FocusSession
                {
                    Id = reader.GetInt64(0),
                    StartUtc = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    EndUtc = reader.IsDBNull(2)
                        ? null
                        : DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    PlannedMinutes = reader.GetInt32(3),
                    Completed = reader.GetInt32(5) != 0,
                    Label = reader.IsDBNull(6) ? null : reader.GetString(6),
                });
            }

            return result;
        }
    }

    internal DateOnly? FirstDayWithUsage()
    {
        if (_disposed)
        {
            return null;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT MIN(day) FROM usage_slice;";
            object? value = command.ExecuteScalar();
            if (value is string text && !string.IsNullOrEmpty(text))
            {
                return ParseDay(text);
            }

            return null;
        }
    }

    internal long RowCount()
    {
        if (_disposed)
        {
            return 0;
        }

        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM usage_slice;";
            return Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        }
    }

    // ---------------------------------------------------------------- maintenance

    internal void PruneOlderThan(int days)
    {
        if (_disposed)
        {
            return;
        }

        DateOnly cutoff = DateOnly.FromDateTime(DateTime.Now).AddDays(-Math.Max(days, 7));
        lock (_gate)
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            using SqliteCommand command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM usage_slice WHERE day < $cutoff;";
            command.Parameters.AddWithValue("$cutoff", DayKey(cutoff));
            _ = command.ExecuteNonQuery();
            command.CommandText = "DELETE FROM usage_event WHERE day < $cutoff;";
            _ = command.ExecuteNonQuery();
            command.CommandText = "DELETE FROM focus_session WHERE day < $cutoff;";
            _ = command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    internal void ClearAllData()
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            using SqliteTransaction transaction = _connection.BeginTransaction();
            using SqliteCommand command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM usage_slice; DELETE FROM usage_event; DELETE FROM focus_session; DELETE FROM app_registry;";
            _ = command.ExecuteNonQuery();
            transaction.Commit();
        }

        Execute("VACUUM;");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            _connection.Dispose();
        }
    }
}

/// <summary>One accumulated sampler delta, ready to be written.</summary>
internal readonly record struct UsageSlice(DateOnly Day, int MinuteOfDay, string AppKey, double Seconds);
