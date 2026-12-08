using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelixTool.Core.Acquisition;
using Microsoft.Data.Sqlite;

namespace HelixTool.Core.Cache;

/// <summary>
/// SQLite-backed implementation of <see cref="ICacheStore"/>.
/// Uses WAL mode for concurrent read access across processes.
/// Artifact files are stored on disk and tracked in SQLite.
/// Uses connection-per-operation with private page caches and WAL for concurrent access.
/// </summary>
public sealed class SqliteCacheStore : ICacheStore
{
    private const int SchemaVersion = 2;
    private const string Iso8601Format = "O";
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorAccessDenied = unchecked((int)0x80070005);
    private const int ArtifactFileRetryCount = 6;
    private const string EncodedNulMetadataPrefix = "hlx:nul-base64\n";
    private const string EncodedMetadataV2Prefix = "hlx:b64:v2:";

    /// <summary>Bound on how long <see cref="Dispose"/> waits for startup maintenance to finish.</summary>
    private static readonly TimeSpan DisposeJoinTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ArtifactFileRetryDelay = TimeSpan.FromMilliseconds(25);

    private readonly CacheOptions _options;
    private readonly string _connectionString;
    private readonly string _artifactsDir;
    private readonly CancellationTokenSource _maintenanceCts = new();
    private int _disposed;

    /// <summary>
    /// Tracks the startup eviction pass so it can be awaited (tests) or joined (<see cref="Dispose"/>).
    /// Never null: eval mode assigns <see cref="Task.CompletedTask"/> and starts no background work.
    /// Internal only — not part of <see cref="ICacheStore"/>.
    /// </summary>
    internal Task StartupMaintenance { get; }

    public SqliteCacheStore(CacheOptions options)
    {
        _options = options;
        var root = options.GetEffectiveCacheRoot();
        var dbPath = Path.Combine(root, "cache.db");
        _artifactsDir = Path.Combine(root, "artifacts");
        if (options.EvalMode)
        {
            // Never chmod or create files inside a read-only snapshot.
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(_artifactsDir);
        }
        else
        {
            EnsurePrivateDirectory(root);
            EnsurePrivateDirectory(_artifactsDir);
            EnsurePrivateDatabaseFile(dbPath);
        }

        // Eval mode: open read-only so SQLite handles any existing WAL correctly and no
        // DDL or PRAGMA mutations can reach the snapshot database.  The WAL file (if any)
        // is intentionally left intact — it may contain committed transactions and SQLite
        // read-only connections follow the WAL without checkpointing it.
        _connectionString = options.EvalMode
            ? $"Data Source={dbPath};Mode=ReadOnly"
            : $"Data Source={dbPath};Cache=Private";

        if (options.EvalMode)
        {
            ValidateEvalSchema();
            // No maintenance in eval mode: nothing to evict, and the snapshot must never
            // gain a -wal/-shm sidecar or any other write.
            StartupMaintenance = Task.CompletedTask;
        }
        else
        {
            InitializeSchema();
            // Pin the eviction cutoff to construction time so the startup pass only ever
            // removes what was already stale when the store was opened — never a row
            // written after the constructor returned. Started asynchronously (not
            // synchronously) so a contended busy_timeout never stalls CLI startup, but the
            // task is retained (not fire-and-forget) so it can be canceled, joined, and its
            // fault observed in Dispose().
            var asOf = DateTimeOffset.UtcNow;
            // Capture the token now, on this thread — not inside the lambda, where the
            // `.Token` getter would run only once the queued work item actually starts. If
            // Dispose's bounded join times out and disposes the CTS before that happens,
            // reading `.Token` late would throw ObjectDisposedException instead of the
            // canceled token this pass needs to observe.
            var maintenanceToken = _maintenanceCts.Token;
            StartupMaintenance = Task.Run(() => EvictExpiredAsync(asOf, maintenanceToken));
        }
    }

    private const UnixFileMode OwnerOnlyDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode GroupOtherMask =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Creates <paramref name="path"/> as 0700 on Unix and tightens an existing broader directory.</summary>
    internal static void EnsurePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, OwnerOnlyDirectoryMode);
        TightenUnixMode(path, OwnerOnlyDirectoryMode);
    }

    /// <summary>Pre-creates cache.db as 0600 on Unix (SQLite gives -wal/-shm the same mode) and tightens an existing file.</summary>
    private static void EnsurePrivateDatabaseFile(string dbPath)
    {
        if (OperatingSystem.IsWindows())
            return;

        if (!File.Exists(dbPath))
        {
            try
            {
                using var _ = new FileStream(dbPath, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.ReadWrite | FileShare.Delete,
                    UnixCreateMode = OwnerOnlyFileMode,
                });
            }
            catch (IOException) when (File.Exists(dbPath))
            {
                // Another process created it concurrently; tighten below.
            }
        }

        TightenUnixMode(dbPath, OwnerOnlyFileMode);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void TightenUnixMode(string path, UnixFileMode ownerMode)
    {
        try
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & GroupOtherMask) != 0)
                File.SetUnixFileMode(path, (mode & ~GroupOtherMask) | ownerMode);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Best effort: e.g. a shared cache directory owned by another user.
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        // Per-connection PRAGMAs (not persisted across connections)
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// <summary>
    /// Read-only schema validation for eval/snapshot mode.
    /// Verifies schema version and table presence without executing any DDL or mutating pragmas.
    /// </summary>
    private void ValidateEvalSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        cmd.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version is not (1 or SchemaVersion))
            throw new InvalidOperationException(
                $"Snapshot schema version mismatch: expected 1 or {SchemaVersion}, found {version}. " +
                "The snapshot was created with a different schema version and cannot be used.");

        // Verify all expected tables exist — no DDL, purely read.
        foreach (var table in new[] { "cache_metadata", "cache_artifacts", "cache_job_state" })
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@t;";
            AddTextParameter(cmd, "@t", table);
            var count = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (count == 0)
                throw new InvalidOperationException(
                    $"Snapshot is malformed: expected table '{table}' not found. " +
                    "The snapshot may be incomplete or from an unsupported version.");
        }

        if (version >= SchemaVersion)
        {
            foreach (var table in new[] { "cache_acquisition_errors" })
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@t;";
                AddTextParameter(cmd, "@t", table);
                var count = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (count == 0)
                    throw new InvalidOperationException(
                        $"Snapshot is malformed: expected table '{table}' not found. " +
                        "The snapshot may be incomplete or from an unsupported version.");
            }
        }
    }

    /// <summary>Normal-mode schema initialization: sets WAL mode, creates tables, stamps version.</summary>
    private void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        cmd.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);

        if (version > SchemaVersion || version < 0)
        {
            // Destructive migration — cache is regenerable data
            cmd.CommandText = """
                DROP TABLE IF EXISTS cache_metadata;
                DROP TABLE IF EXISTS cache_artifacts;
                DROP TABLE IF EXISTS cache_job_state;
                DROP TABLE IF EXISTS cache_acquisition_errors;
                """;
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = "PRAGMA journal_mode=WAL;";
        cmd.ExecuteNonQuery();

        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS cache_metadata (
                cache_key   TEXT PRIMARY KEY,
                json_value  TEXT NOT NULL,
                created_at  TEXT NOT NULL,
                expires_at  TEXT NOT NULL,
                job_id      TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_metadata_expires ON cache_metadata(expires_at);
            CREATE INDEX IF NOT EXISTS idx_metadata_job ON cache_metadata(job_id);

            CREATE TABLE IF NOT EXISTS cache_artifacts (
                cache_key       TEXT PRIMARY KEY,
                file_path       TEXT NOT NULL,
                file_size       INTEGER NOT NULL,
                created_at      TEXT NOT NULL,
                last_accessed   TEXT NOT NULL,
                job_id          TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_artifacts_accessed ON cache_artifacts(last_accessed);
            CREATE INDEX IF NOT EXISTS idx_artifacts_job ON cache_artifacts(job_id);

            CREATE TABLE IF NOT EXISTS cache_job_state (
                job_id       TEXT PRIMARY KEY,
                is_completed INTEGER NOT NULL,
                finished_at  TEXT,
                cached_at    TEXT NOT NULL,
                expires_at   TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS cache_acquisition_errors (
                cache_key   TEXT PRIMARY KEY,
                error_json  TEXT NOT NULL,
                kind        TEXT NOT NULL,
                provider    TEXT NOT NULL,
                operation   TEXT NOT NULL,
                recorded_at TEXT NOT NULL,
                expires_at  TEXT NOT NULL,
                job_id      TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_acquisition_errors_expires ON cache_acquisition_errors(expires_at);
            CREATE INDEX IF NOT EXISTS idx_acquisition_errors_job ON cache_acquisition_errors(job_id);
            """;
        cmd.ExecuteNonQuery();

        cmd.CommandText = $"PRAGMA user_version={SchemaVersion};";
        cmd.ExecuteNonQuery();
    }

    public Task<string?> GetMetadataAsync(string cacheKey, CancellationToken ct = default)
        => GetMetadataAsync(cacheKey, ignoreTtl: false, ct);

    /// <inheritdoc />
    public Task<string?> GetMetadataIgnoringTtlAsync(string cacheKey, CancellationToken ct = default)
        => GetMetadataAsync(cacheKey, ignoreTtl: true, ct);

    private Task<string?> GetMetadataAsync(string cacheKey, bool ignoreTtl, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        if (_options.EvalMode || ignoreTtl)
        {
            cmd.CommandText = "SELECT json_value FROM cache_metadata WHERE cache_key = @key;";
            AddTextParameter(cmd, "@key", cacheKey);
        }
        else
        {
            cmd.CommandText = """
                SELECT json_value FROM cache_metadata WHERE cache_key = @key AND
                    (expires_at > @now OR (@bytes AND EXISTS
                        (SELECT 1 FROM cache_artifacts WHERE cache_key = @key)));
                """;
            AddTextParameter(cmd, "@key", cacheKey);
            cmd.Parameters.AddWithValue("@bytes", AzDO.AzdoByteDescriptorValidator.IsByteKey(cacheKey));
            AddTextParameter(cmd, "@now", DateTimeOffset.UtcNow.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        }

        var result = cmd.ExecuteScalar() as string;
        return Task.FromResult(DecodeMetadataValue(result));
    }

    public Task SetMetadataAsync(string cacheKey, string jsonValue, TimeSpan ttl, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Eval mode: snapshot is read-only; discard writes silently.
        if (_options.EvalMode) return Task.CompletedTask;
        var now = DateTimeOffset.UtcNow;
        // Extract jobId from cache key (format: "job:{jobId}:...")
        var jobId = ExtractJobId(cacheKey);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO cache_metadata (cache_key, json_value, created_at, expires_at, job_id)
            VALUES (@key, @value, @created, @expires, @jobId);
            """;
        AddTextParameter(cmd, "@key", cacheKey);
        AddTextParameter(cmd, "@value", EncodeMetadataValue(jsonValue));
        AddTextParameter(cmd, "@created", now.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@expires", (now + ttl).ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@jobId", jobId);
        cmd.ExecuteNonQuery();

        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM cache_acquisition_errors WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);
        cmd.ExecuteNonQuery();

        tx.Commit();
        return Task.CompletedTask;
    }

    internal static string EncodeMetadataValue(string value)
    {
        if (value.IndexOf('\0') < 0 &&
            !value.StartsWith(EncodedNulMetadataPrefix, StringComparison.Ordinal) &&
            !value.StartsWith(EncodedMetadataV2Prefix, StringComparison.Ordinal))
        {
            return value;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return $"{EncodedMetadataV2Prefix}{bytes.Length}:{hash}\n{Convert.ToBase64String(bytes)}";
    }

    internal static string? DecodeMetadataValue(string? value)
    {
        if (value is null)
            return null;
        if (value.StartsWith(EncodedMetadataV2Prefix, StringComparison.Ordinal))
        {
            return DecodeV2MetadataValue(value) ?? value;
        }

        if (!value.StartsWith(EncodedNulMetadataPrefix, StringComparison.Ordinal))
            return value;

        var payload = value[EncodedNulMetadataPrefix.Length..];
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            return decoded.IndexOf('\0') >= 0 ||
                   decoded.StartsWith(EncodedNulMetadataPrefix, StringComparison.Ordinal) ||
                   decoded.StartsWith(EncodedMetadataV2Prefix, StringComparison.Ordinal)
                ? decoded
                : value;
        }
        catch (FormatException)
        {
            return value;
        }
    }

    private static string? DecodeV2MetadataValue(string value)
    {
        var newline = value.IndexOf('\n', EncodedMetadataV2Prefix.Length);
        if (newline < 0)
            return null;

        var header = value[EncodedMetadataV2Prefix.Length..newline];
        var parts = header.Split(':');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedLength) ||
            expectedLength < 0 ||
            parts[1].Length != 64)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value[(newline + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }

        if (bytes.Length != expectedLength)
            return null;

        var actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(actualHash, parts[1], StringComparison.Ordinal))
            return null;

        return Encoding.UTF8.GetString(bytes);
    }

    private static void AddTextParameter(SqliteCommand command, string name, string? value)
    {
        if (value is not null && value.IndexOf('\0') >= 0)
            throw new ArgumentException($"SQLite TEXT parameter '{name}' contains a NUL character and must be encoded before binding.", nameof(value));

        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value);
    }

    public async Task<Stream?> GetArtifactAsync(string cacheKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path FROM cache_artifacts WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);

        var relPath = cmd.ExecuteScalar() as string;
        if (relPath == null) return null;

        var fullPath = Path.Combine(_artifactsDir, relPath);
        CacheSecurity.ValidatePathWithinRoot(fullPath, _artifactsDir);

        // Update last_accessed (skipped in eval mode to keep snapshot immutable)
        if (!_options.EvalMode)
        {
            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE cache_artifacts SET last_accessed = @now WHERE cache_key = @key;";
            AddTextParameter(upd, "@now", DateTimeOffset.UtcNow.ToString(Iso8601Format, CultureInfo.InvariantCulture));
            AddTextParameter(upd, "@key", cacheKey);
            upd.ExecuteNonQuery();
        }

        for (var attempt = 0; attempt < ArtifactFileRetryCount; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (IsArtifactOpenRetryable(ex))
            {
                if (attempt + 1 == ArtifactFileRetryCount)
                    break;
                await Task.Delay(ArtifactFileRetryDelay, ct);
            }
        }

        if (!File.Exists(fullPath) && !_options.EvalMode)
        {
            using var tx = conn.BeginTransaction();
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM cache_artifacts WHERE cache_key = @key;";
            AddTextParameter(del, "@key", cacheKey);
            del.ExecuteNonQuery();
            if (AzDO.AzdoByteDescriptorValidator.IsByteKey(cacheKey))
            {
                del.CommandText = "DELETE FROM cache_metadata WHERE cache_key = @key;";
                del.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return null;
    }

    public async Task SetArtifactAsync(string cacheKey, Stream content, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Eval mode: snapshot is read-only; discard writes silently.
        if (_options.EvalMode) return;
        var jobId = ExtractJobId(cacheKey);

        // Build relative path: {jobId[0:8]}/{rest-of-key-sanitized}
        var prefix = CacheSecurity.SanitizePathSegment(jobId.Length >= 8 ? jobId[..8] : jobId);
        var safeName = CacheSecurity.SanitizePathSegment(cacheKey.Replace(':', '_'));
        if (AzDO.AzdoByteDescriptorValidator.IsByteKey(cacheKey))
        {
            // Opaque keys are not portable filenames (colons, reserved names, and long paths).
            var hash = AzDO.AzdoDownloadPaths.Hash(cacheKey);
            prefix = hash[..2];
            safeName = hash;
        }
        var relPath = Path.Combine(prefix, safeName);
        var fullPath = Path.Combine(_artifactsDir, relPath);
        CacheSecurity.ValidatePathWithinRoot(fullPath, _artifactsDir);

        var privateBytes = AzDO.AzdoByteDescriptorValidator.IsByteKey(cacheKey);
        if (privateBytes && !OperatingSystem.IsWindows())
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        // Write-then-rename pattern (unique temp name to avoid concurrent collisions)
        var tempPath = fullPath + $".tmp.{Guid.NewGuid():N}";
        try
        {
            var writeOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (privateBytes && !OperatingSystem.IsWindows())
                writeOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var fs = new FileStream(tempPath, writeOptions);
            await content.CopyToAsync(fs, ct);
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }

        // Replace preserves existing readers' handles; Move atomically creates an absent file.
        // Retry contention, accepting an identical competing publication or otherwise skipping
        // the cache write without recording a row for bytes that were never published.
        try
        {
            if (!await TryPublishArtifactAsync(tempPath, fullPath, ct))
                return;
        }
        finally
        {
            // An identical destination also counts as success, but leaves our temp file behind.
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup must not mask publication failure or cancellation.
            }
        }

        var fileSize = new FileInfo(fullPath).Length;
        var now = DateTimeOffset.UtcNow;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO cache_artifacts (cache_key, file_path, file_size, created_at, last_accessed, job_id)
            VALUES (@key, @path, @size, @created, @accessed, @jobId);
            """;
        AddTextParameter(cmd, "@key", cacheKey);
        AddTextParameter(cmd, "@path", relPath);
        cmd.Parameters.AddWithValue("@size", fileSize);
        AddTextParameter(cmd, "@created", now.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@accessed", now.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@jobId", jobId);
        cmd.ExecuteNonQuery();

        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM cache_acquisition_errors WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);
        cmd.ExecuteNonQuery();

        tx.Commit();

        // Evict if over cap
        await EvictLruIfOverCapAsync(ct);
    }

    public Task RetainArtifactsAsync(TimeSpan duration, CancellationToken ct = default)
        => SetMetadataAsync("hlx:artifact-retention-lease", "true", duration, ct);

    private static bool HasArtifactRetentionLease(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM cache_metadata WHERE cache_key='hlx:artifact-retention-lease' AND expires_at > @now;";
        AddTextParameter(cmd, "@now", DateTimeOffset.UtcNow.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    public Task<AcquisitionError?> GetAcquisitionErrorAsync(string cacheKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            if (_options.EvalMode)
            {
                cmd.CommandText = """
                    SELECT error_json, recorded_at
                    FROM cache_acquisition_errors
                    WHERE cache_key = @key;
                    """;
                AddTextParameter(cmd, "@key", cacheKey);
            }
            else
            {
                cmd.CommandText = """
                    SELECT error_json, recorded_at
                    FROM cache_acquisition_errors
                    WHERE cache_key = @key AND expires_at > @now;
                    """;
                AddTextParameter(cmd, "@key", cacheKey);
                AddTextParameter(cmd, "@now", DateTimeOffset.UtcNow.ToString(Iso8601Format, CultureInfo.InvariantCulture));
            }

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return Task.FromResult<AcquisitionError?>(null);

            var json = reader.GetString(0);
            var recordedAtText = reader.GetString(1);
            var error = JsonSerializer.Deserialize<AcquisitionError>(json, AcquisitionJsonOptions.Default);
            if (error is null)
                throw new JsonException("Stored acquisition error is null.");

            var recordedAt = DateTimeOffset.Parse(recordedAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            return Task.FromResult<AcquisitionError?>(error with { RecordedAt = recordedAt });
        }
        catch (SqliteException ex) when (_options.EvalMode && ex.SqliteErrorCode == 1 && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<AcquisitionError?>(null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new HlxAcquisitionException(AcquisitionErrorFactory.Create(
                AcquisitionErrorKind.InvalidResponse,
                "cache",
                "deserialize_cache_entry",
                new Dictionary<string, object?> { ["key"] = cacheKey },
                "Cached acquisition error snapshot entry is corrupt or not valid JSON."),
                ex);
        }
    }

    public Task SetAcquisitionErrorAsync(string cacheKey, AcquisitionError error, TimeSpan ttl, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_options.EvalMode) return Task.CompletedTask;

        var now = DateTimeOffset.UtcNow;
        var storedError = error with
        {
            Source = null,
            Replayed = null,
            RecordedAt = null
        };
        var jobId = ExtractJobId(cacheKey);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO cache_acquisition_errors
                (cache_key, error_json, kind, provider, operation, recorded_at, expires_at, job_id)
            VALUES
                (@key, @json, @kind, @provider, @operation, @recorded, @expires, @jobId);
            """;
        AddTextParameter(cmd, "@key", cacheKey);
        AddTextParameter(cmd, "@json", JsonSerializer.Serialize(storedError, AcquisitionJsonOptions.Default));
        AddTextParameter(cmd, "@kind", KindWireName(storedError.Kind));
        AddTextParameter(cmd, "@provider", storedError.Provider);
        AddTextParameter(cmd, "@operation", storedError.Operation);
        AddTextParameter(cmd, "@recorded", now.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@expires", (now + ttl).ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@jobId", jobId);
        cmd.ExecuteNonQuery();

        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM cache_metadata WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);
        cmd.ExecuteNonQuery();

        cmd.Parameters.Clear();
        cmd.CommandText = "SELECT file_path FROM cache_artifacts WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);
        var artifactPath = cmd.ExecuteScalar() as string;
        if (artifactPath is not null)
        {
            TryDeleteArtifactFile(artifactPath);

            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM cache_artifacts WHERE cache_key = @key;";
            AddTextParameter(cmd, "@key", cacheKey);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return Task.CompletedTask;
    }

    public Task DeleteAcquisitionErrorAsync(string cacheKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_options.EvalMode) return Task.CompletedTask;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM cache_acquisition_errors WHERE cache_key = @key;";
        AddTextParameter(cmd, "@key", cacheKey);
        cmd.ExecuteNonQuery();

        return Task.CompletedTask;
    }

    private static async Task<bool> TryPublishArtifactAsync(
        string tempPath,
        string fullPath,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < ArtifactFileRetryCount; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(fullPath))
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null);
                else
                    File.Move(tempPath, fullPath);
                return true;
            }
            catch (Exception ex) when (IsArtifactPublishRetryable(ex))
            {
                if (attempt + 1 == ArtifactFileRetryCount)
                    break;
                await Task.Delay(ArtifactFileRetryDelay, ct);
            }
        }

        // Windows ReplaceFile can report ERROR_UNABLE_TO_REMOVE_REPLACED rather than
        // ERROR_SHARING_VIOLATION when a reader omits delete sharing. A competing writer's
        // identical bytes are already usable even if that handle outlives our retry budget.
        try
        {
            ct.ThrowIfCancellationRequested();
            await using var pending = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var destination = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (pending.Length != destination.Length)
                return false;

            var expectedHash = await SHA256.HashDataAsync(pending, ct);
            var actualHash = await SHA256.HashDataAsync(destination, ct);
            return expectedHash.AsSpan().SequenceEqual(actualHash);
        }
        catch (Exception ex) when (IsArtifactPublishRetryable(ex))
        {
            return false;
        }
    }

    private static bool IsArtifactOpenRetryable(Exception ex) =>
        ex is FileNotFoundException or DirectoryNotFoundException || IsArtifactSharingException(ex);

    private static bool IsArtifactPublishRetryable(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private static bool IsArtifactSharingException(Exception ex) =>
        ex is IOException ioEx && (ioEx.HResult == ErrorSharingViolation || ioEx.HResult == ErrorAccessDenied) ||
        ex is UnauthorizedAccessException;

    public Task<bool?> IsJobCompletedAsync(string jobId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        if (_options.EvalMode)
        {
            cmd.CommandText = "SELECT is_completed FROM cache_job_state WHERE job_id = @jobId;";
            AddTextParameter(cmd, "@jobId", jobId);
        }
        else
        {
            cmd.CommandText = "SELECT is_completed FROM cache_job_state WHERE job_id = @jobId AND expires_at > @now;";
            AddTextParameter(cmd, "@jobId", jobId);
            AddTextParameter(cmd, "@now", DateTimeOffset.UtcNow.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        }

        var result = cmd.ExecuteScalar();
        if (result == null) return Task.FromResult<bool?>(null);
        return Task.FromResult<bool?>(Convert.ToInt32(result, CultureInfo.InvariantCulture) != 0);
    }

    public Task SetJobCompletedAsync(string jobId, bool completed, TimeSpan ttl, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Eval mode: snapshot is read-only; discard writes silently.
        if (_options.EvalMode) return Task.CompletedTask;
        var now = DateTimeOffset.UtcNow;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO cache_job_state (job_id, is_completed, finished_at, cached_at, expires_at)
            VALUES (@jobId, @completed, @finished, @cached, @expires);
            """;
        AddTextParameter(cmd, "@jobId", jobId);
        cmd.Parameters.AddWithValue("@completed", completed ? 1 : 0);
        AddTextParameter(cmd, "@finished", completed ? now.ToString(Iso8601Format, CultureInfo.InvariantCulture) : null);
        AddTextParameter(cmd, "@cached", now.ToString(Iso8601Format, CultureInfo.InvariantCulture));
        AddTextParameter(cmd, "@expires", (now + ttl).ToString(Iso8601Format, CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Eval mode: snapshot is read-only — reject before touching any artifact or SQL.
        if (_options.EvalMode)
            throw new InvalidOperationException(
                "Cannot clear cache in eval mode: the snapshot is read-only. " +
                "Clearing would irreversibly destroy snapshot artifacts.");

        // Delete artifact files
        try
        {
            if (Directory.Exists(_artifactsDir))
                Directory.Delete(_artifactsDir, recursive: true);
            EnsurePrivateDirectory(_artifactsDir);
        }
        catch (IOException) { /* Best effort */ }

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM cache_metadata;
            DELETE FROM cache_artifacts;
            DELETE FROM cache_job_state;
            DELETE FROM cache_acquisition_errors;
            """;
        cmd.ExecuteNonQuery();

        return Task.CompletedTask;
    }

    public Task<CacheStatus> GetStatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        int metadataCount;
        int artifactCount;
        long totalSize;
        string? oldest = null;
        string? newest = null;

        using var conn = OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM cache_metadata;";
            metadataCount = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(file_size), 0) FROM cache_artifacts;";
            using var reader = cmd.ExecuteReader();
            reader.Read();
            artifactCount = reader.GetInt32(0);
            totalSize = reader.GetInt64(1);
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT MIN(ts), MAX(ts) FROM (
                    SELECT MIN(created_at) AS ts FROM cache_metadata
                    UNION ALL
                    SELECT MAX(created_at) AS ts FROM cache_metadata
                    UNION ALL
                    SELECT MIN(created_at) AS ts FROM cache_artifacts
                    UNION ALL
                    SELECT MAX(created_at) AS ts FROM cache_artifacts
                );
                """;
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                oldest = reader.IsDBNull(0) ? null : reader.GetString(0);
                newest = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }

        var oldestOffset = oldest != null ? DateTimeOffset.Parse(oldest, CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        var newestOffset = newest != null ? DateTimeOffset.Parse(newest, CultureInfo.InvariantCulture) : (DateTimeOffset?)null;

        return Task.FromResult(new CacheStatus(
            totalSize,
            metadataCount,
            artifactCount,
            oldestOffset,
            newestOffset,
            _options.MaxSizeBytes));
    }

    /// <summary>
    /// Remove expired metadata and old artifact files; LRU-evict if over max size.
    /// Evaluates the current time at call time — this is the public, on-demand contract and
    /// is intentionally distinct from the startup pass, which pins its cutoff to construction
    /// time (see the constructor).
    /// </summary>
    public Task EvictExpiredAsync(CancellationToken ct = default) =>
        EvictExpiredAsync(DateTimeOffset.UtcNow, ct);

    private Task EvictExpiredAsync(DateTimeOffset asOf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Eval mode: never mutate the snapshot.
        if (_options.EvalMode) return Task.CompletedTask;
        var now = asOf.ToString(Iso8601Format, CultureInfo.InvariantCulture);
        var cutoff = (asOf - _options.ArtifactMaxAge).ToString(Iso8601Format, CultureInfo.InvariantCulture);

        using var conn = OpenConnection();
        if (HasArtifactRetentionLease(conn)) return Task.CompletedTask;

        // Remove expired metadata
        ct.ThrowIfCancellationRequested();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DELETE FROM cache_metadata WHERE expires_at < @now AND NOT (
                    (cache_key GLOB 'azdo:*:artifactbytes:v1:*' OR
                     cache_key GLOB 'azdo:*:artifactmemberbytes:v1:*' OR
                     cache_key GLOB 'azdo:*:testattachmentbytes:v1:*' OR
                     cache_key GLOB 'azdo:*:testattachmentmemberbytes:v1:*')
                    AND EXISTS (SELECT 1 FROM cache_artifacts a WHERE a.cache_key = cache_metadata.cache_key));
                """;
            AddTextParameter(cmd, "@now", now);
            cmd.ExecuteNonQuery();
        }

        // Remove expired job state
        ct.ThrowIfCancellationRequested();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM cache_job_state WHERE expires_at < @now;";
            AddTextParameter(cmd, "@now", now);
            cmd.ExecuteNonQuery();
        }

        // Remove expired recorded acquisition failures
        ct.ThrowIfCancellationRequested();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM cache_acquisition_errors WHERE expires_at < @now;";
            AddTextParameter(cmd, "@now", now);
            cmd.ExecuteNonQuery();
        }

        // Remove old artifacts (by last access)
        ct.ThrowIfCancellationRequested();
        List<(string Key, string Path)> toDelete;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT cache_key, file_path FROM cache_artifacts WHERE last_accessed < @cutoff;";
            AddTextParameter(cmd, "@cutoff", cutoff);
            using var reader = cmd.ExecuteReader();

            toDelete = new List<(string Key, string Path)>();
            while (reader.Read())
                toDelete.Add((reader.GetString(0), reader.GetString(1)));
        }

        DeleteArtifactRows(conn, toDelete, ct);

        return Task.CompletedTask;
    }

    private Task EvictLruIfOverCapAsync(CancellationToken ct)
    {
        if (_options.MaxSizeBytes <= 0) return Task.CompletedTask;

        using var conn = OpenConnection();
        if (HasArtifactRetentionLease(conn)) return Task.CompletedTask;

        // Get total artifact size
        long totalSize;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(SUM(file_size), 0) FROM cache_artifacts;";
            totalSize = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (totalSize <= _options.MaxSizeBytes) return Task.CompletedTask;

        // LRU eviction — delete oldest-accessed until under cap
        List<(string Key, string Path)> toDelete;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT cache_key, file_path, file_size FROM cache_artifacts ORDER BY last_accessed ASC;";
            using var reader = cmd.ExecuteReader();

            toDelete = new List<(string Key, string Path)>();
            while (reader.Read() && totalSize > _options.MaxSizeBytes)
            {
                var key = reader.GetString(0);
                var path = reader.GetString(1);
                var size = reader.GetInt64(2);
                toDelete.Add((key, path));
                totalSize -= size;
            }
        }

        DeleteArtifactRows(conn, toDelete, ct);

        return Task.CompletedTask;
    }

    private void DeleteArtifactRows(SqliteConnection conn, List<(string Key, string Path)> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        using var tx = conn.BeginTransaction();
        foreach (var (key, relPath) in items)
        {
            ct.ThrowIfCancellationRequested();

            TryDeleteArtifactFile(relPath);

            // Delete row
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM cache_artifacts WHERE cache_key = @key;";
            AddTextParameter(del, "@key", key);
            del.ExecuteNonQuery();
            if (AzDO.AzdoByteDescriptorValidator.IsByteKey(key))
            {
                del.CommandText = "DELETE FROM cache_metadata WHERE cache_key = @key;";
                del.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    private void TryDeleteArtifactFile(string relPath)
    {
        try
        {
            var fullPath = Path.Combine(_artifactsDir, relPath);
            CacheSecurity.ValidatePathWithinRoot(fullPath, _artifactsDir);
            if (File.Exists(fullPath)) File.Delete(fullPath);
        }
        catch (IOException) { /* file may have been deleted externally */ }
    }

    private static string ExtractJobId(string cacheKey)
    {
        // Cache keys are "job:{jobId}:..." — extract the jobId segment
        if (cacheKey.StartsWith("job:", StringComparison.Ordinal))
        {
            var end = cacheKey.IndexOf(':', 4);
            if (end > 4) return cacheKey[4..end];
        }
        return cacheKey;
    }

    private static string KindWireName(AcquisitionErrorKind kind)
        => JsonSerializer.Deserialize<string>(
            JsonSerializer.Serialize(kind, AcquisitionJsonOptions.Default),
            AcquisitionJsonOptions.Default)!;

    public void Dispose()
    {
        // Idempotency guard — second and later calls return immediately. Required because
        // fixtures and callers can dispose the same store from overlapping paths.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            // Cancel before waiting — never after.
            _maintenanceCts.Cancel();

            var completedInTime = false;
            try
            {
                // Join, bounded. Generous against the 5s busy_timeout in OpenConnection, and
                // still a bound, so a pathological lock cannot hang a CLI exit forever.
                completedInTime = StartupMaintenance.Wait(DisposeJoinTimeout);
            }
            catch (AggregateException ex)
            {
                // Narrow, expected set only: cancellation (we asked for it above), SQLite lock
                // contention / read-only database (cache data is regenerable), and an artifact
                // file removed externally (already the precedent in DeleteArtifactRows).
                // Anything else is a real bug and must propagate, not be laundered into silence.
                ex.Handle(e => e is OperationCanceledException or SqliteException or IOException);
                completedInTime = true; // Wait() only throws once the task has actually completed.
            }

            if (!completedInTime)
            {
                // The pass did not finish within the bound. Attach a fault-observing
                // continuation so a later exception can never resurface as an unobserved
                // TaskScheduler exception; do not block disposal on it any further.
                StartupMaintenance.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        finally
        {
            // Runs even when an unexpected fault above propagates out of Dispose — cleanup
            // must never be skipped just because the join surfaced a real bug.

            // Dispose the CTS strictly after the join — disposing it earlier would hand the
            // still-running pass a disposed token.
            _maintenanceCts.Dispose();

            // No persistent connection to dispose — connections are opened/closed per operation.
            // Release only this store's own connection-string pool group, never the
            // process-global pool set: SqliteConnection.ClearAllPools() would drop every other
            // concurrently live store's warm pool and mark its leased connections non-poolable.
            // A fresh, unopened SqliteConnection is enough to bind the target pool group — the
            // group is resolved from the ConnectionString setter, so opening it is unnecessary
            // and the connection must not be cached beyond this call.
            using var poolHandle = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(poolHandle);
        }
    }
}
