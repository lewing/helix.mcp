// Integration tests for SqliteCacheStore (L-CACHE-6 through L-CACHE-8).
// Uses temp directories with real SQLite database files for proper integration testing.
// SqliteCacheStore requires file-based SQLite (constructor calls Directory.CreateDirectory).

using System.Globalization;
using System.Text;
using System.Text.Json;
using HelixTool.Core;
using HelixTool.Core.Acquisition;
using HelixTool.Core.Cache;
using Microsoft.Data.Sqlite;
using Xunit;

namespace HelixTool.Tests;

public class SqliteCacheStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly CacheOptions _opts;
    private readonly SqliteCacheStore _store;

    public SqliteCacheStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hlx-test-{Guid.NewGuid():N}");
        _opts = new CacheOptions { CacheRoot = _tempDir };
        _store = new SqliteCacheStore(_opts);
    }

    public void Dispose()
    {
        _store.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* cleanup best-effort */ }
    }

    // =========================================================================
    // L-CACHE-6: CRUD operations
    // =========================================================================

    // --- Metadata ---

    [Fact]
    public void Constructor_OnUnix_CreatesOwnerOnlyDirectoriesAndDatabase()
    {
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode groupOrOther =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var root = _opts.GetEffectiveCacheRoot();
        Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(root) & groupOrOther);
        Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(Path.Combine(root, "artifacts")) & groupOrOther);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(root, "cache.db")));

        // Pre-existing caches created with default permissions are tightened on open.
        var legacyOptions = new CacheOptions { CacheRoot = Path.Combine(_tempDir, "legacy") };
        var legacyRoot = legacyOptions.GetEffectiveCacheRoot();
        Directory.CreateDirectory(Path.Combine(legacyRoot, "artifacts"));
        File.SetUnixFileMode(legacyRoot, (UnixFileMode)0b111_101_101);
        File.SetUnixFileMode(Path.Combine(legacyRoot, "artifacts"), (UnixFileMode)0b111_101_101);
        using (new SqliteCacheStore(legacyOptions))
        {
        }
        File.SetUnixFileMode(Path.Combine(legacyRoot, "cache.db"), (UnixFileMode)0b110_100_100);
        using (new SqliteCacheStore(legacyOptions))
        {
        }

        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(legacyRoot));
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(legacyRoot, "artifacts")));
        Assert.Equal((UnixFileMode)0b110_000_000, File.GetUnixFileMode(Path.Combine(legacyRoot, "cache.db")));
    }

    [Fact]
    public async Task Metadata_SetThenGet_ReturnsStoredValue()
    {
        const string key = "job:abc123:details";
        const string json = "{\"Name\":\"test-job\"}";

        await _store.SetMetadataAsync(key, json, TimeSpan.FromHours(4));
        var result = await _store.GetMetadataAsync(key);

        Assert.Equal(json, result);
    }

    [Fact]
    public async Task Metadata_MarkerPrefixedValueRoundTripsLosslessly_Finding4168886828()
    {
        const string key = "job:marker-prefix:details";
        const string value = "hlx:nul-base64\nthis-is-not-base64-but-is-valid-metadata";

        await _store.SetMetadataAsync(key, value, TimeSpan.FromHours(4));
        var result = await _store.GetMetadataAsync(key);

        Assert.Equal(value, result);
    }

    [Fact]
    public async Task Metadata_LegacyMarkerPlaintextWithValidBase64Suffix_RoundTripsAsPlaintext()
    {
        const string key = "job:legacy-marker-plaintext:details";
        const string value = "hlx:nul-base64\nSGVsbG8=";
        await InsertRawMetadataAsync(_opts, key, value);

        var result = await _store.GetMetadataAsync(key);

        Assert.Equal(value, result);
    }

    [Fact]
    public async Task Metadata_Existing154EncodedNulRow_StillDecodes()
    {
        const string key = "job:legacy-154-encoded:details";
        const string decoded = "before\0after";
        var encoded = "hlx:nul-base64\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(decoded));
        await InsertRawMetadataAsync(_opts, key, encoded);

        var result = await _store.GetMetadataAsync(key);

        Assert.Equal(decoded, result);
    }

    [Fact]
    public async Task Metadata_Existing154EncodedMarkerPrefixedRow_StillDecodesAfterSnapshotExport()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hlx-legacy-154-snapshot-{Guid.NewGuid():N}");
        var snapshot = Path.Combine(root, "snapshot");
        const string key = "job:legacy-154-snapshot:details";
        const string decoded = "hlx:nul-base64\nthis-was-intentionally-encoded";
        var encoded = "hlx:nul-base64\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(decoded));
        try
        {
            var options = new CacheOptions { CacheRoot = root };
            using (var writer = new SqliteCacheStore(options))
            {
                await writer.StartupMaintenance;
                await InsertRawMetadataAsync(options, key, encoded);
            }

            await SnapshotExporter.ExportAsync(Path.Combine(root, "public"), snapshot);
            var validation = await SnapshotValidator.ValidateAsync(snapshot);
            Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Errors));

            using var eval = new SqliteCacheStore(new CacheOptions { CacheRoot = snapshot, EvalMode = true });
            var result = await eval.GetMetadataAsync(key);
            Assert.Equal(decoded, result);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Metadata_PureWeenLargeRawLogReproducer_RoundTripsExactBytes_Gist6403762()
    {
        var payload = new string('A', 6329) + "first line\nsecond line\n";
        var prefixed = "\0raw\n" + payload;
        Assert.Equal(6352, Encoding.UTF8.GetByteCount(payload));
        Assert.Equal(6357, Encoding.UTF8.GetByteCount(prefixed));

        await _store.SetMetadataAsync("control", payload, TimeSpan.FromHours(4));
        await _store.SetMetadataAsync("prefixed", prefixed, TimeSpan.FromHours(4));

        var control = await _store.GetMetadataAsync("control");
        var actualPrefixed = await _store.GetMetadataAsync("prefixed");
        Assert.Equal(payload, control);
        Assert.Equal(prefixed, actualPrefixed);
        Assert.Equal(6352, Encoding.UTF8.GetByteCount(control!));
        Assert.Equal(6357, Encoding.UTF8.GetByteCount(actualPrefixed!));
    }

    [Fact]
    public async Task Metadata_SmallNulPayload_RoundTripsExactTwentyEightBytes_Gist6403762()
    {
        var value = new string('A', 13) + "\0" + new string('B', 14);
        Assert.Equal(28, Encoding.UTF8.GetByteCount(value));

        await _store.SetMetadataAsync("small-nul", value, TimeSpan.FromHours(4));
        var result = await _store.GetMetadataAsync("small-nul");

        Assert.Equal(value, result);
        Assert.Equal(28, Encoding.UTF8.GetByteCount(result!));
    }

    public static IEnumerable<object[]> NulPayloadThresholds()
    {
        foreach (var size in new[] { 1024, 4096, 6144, 65536, 1024 * 1024 })
        foreach (var position in new[] { "start", "middle", "end" })
            yield return [size, position];
    }

    [Theory]
    [MemberData(nameof(NulPayloadThresholds))]
    public async Task Metadata_NulPayloadsAroundStorageThresholds_RoundTrip_Gist6403762(int byteCount, string nulPosition)
    {
        var value = CreateAsciiPayloadWithNul(byteCount, nulPosition);
        Assert.Equal(byteCount, Encoding.UTF8.GetByteCount(value));
        var key = $"threshold:{byteCount}:{nulPosition}";

        await _store.SetMetadataAsync(key, value, TimeSpan.FromHours(4));
        var result = await _store.GetMetadataAsync(key);

        Assert.Equal(value, result);
        Assert.Equal(byteCount, Encoding.UTF8.GetByteCount(result!));
    }

    [Fact]
    public async Task AcquisitionErrors_NulContainingContent_RoundTrips_Gist6403762()
    {
        var error = AcquisitionErrorFactory.Create(
            AcquisitionErrorKind.InvalidResponse,
            "cache",
            "deserialize_cache_entry",
            new Dictionary<string, object?> { ["key"] = "log\0key" },
            "before\0after");

        await _store.SetAcquisitionErrorAsync("job:nul-error:details", error, TimeSpan.FromHours(1));
        var result = await _store.GetAcquisitionErrorAsync("job:nul-error:details");

        Assert.NotNull(result);
        Assert.Equal("before\0after", result!.Message);
        Assert.Equal("log\0key", Assert.IsType<JsonElement>(result.Resource["key"]).GetString());
    }

    [Fact]
    public async Task JobState_NulContainingJobId_IsRejected_Gist6403762()
    {
        const string jobId = "job-prefix\0job-suffix";

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => _store.SetJobCompletedAsync(jobId, completed: true, TimeSpan.FromHours(1)));

        Assert.Contains("NUL", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Metadata_GetNonExistent_ReturnsNull()
    {
        var result = await _store.GetMetadataAsync("nonexistent-key");

        Assert.Null(result);
    }

    [Fact]
    public async Task Metadata_SetTwice_OverwritesPreviousValue()
    {
        const string key = "job:abc123:details";
        await _store.SetMetadataAsync(key, "{\"v\":1}", TimeSpan.FromHours(1));
        await _store.SetMetadataAsync(key, "{\"v\":2}", TimeSpan.FromHours(1));

        var result = await _store.GetMetadataAsync(key);

        Assert.Equal("{\"v\":2}", result);
    }

    [Fact]
    public async Task Metadata_ExpiredEntry_ReturnsNull()
    {
        const string key = "job:expired:details";
        // Set with TTL of 0 (already expired)
        await _store.SetMetadataAsync(key, "{\"old\":true}", TimeSpan.Zero);

        var result = await _store.GetMetadataAsync(key);

        Assert.Null(result);
    }

    // --- Artifacts ---

    [Fact]
    public async Task Artifact_SetThenGet_ReturnsStreamWithSameContent()
    {
        const string key = "job:abc123:wi:test:console";
        var content = System.Text.Encoding.UTF8.GetBytes("console log content here");
        using var inputStream = new MemoryStream(content);

        await _store.SetArtifactAsync(key, inputStream);
        var result = await _store.GetArtifactAsync(key);

        Assert.NotNull(result);
        using var reader = new StreamReader(result!);
        var text = await reader.ReadToEndAsync();
        Assert.Equal("console log content here", text);
    }

    [Fact]
    public async Task Artifact_GetNonExistent_ReturnsNull()
    {
        var result = await _store.GetArtifactAsync("nonexistent-artifact");

        Assert.Null(result);
    }

    // --- Job state ---

    [Fact]
    public async Task JobState_SetCompleted_ReturnsTrue()
    {
        const string jobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
        await _store.SetJobCompletedAsync(jobId, completed: true, TimeSpan.FromHours(4));

        var result = await _store.IsJobCompletedAsync(jobId);

        Assert.True(result);
    }

    [Fact]
    public async Task JobState_SetRunning_ReturnsFalse()
    {
        const string jobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
        await _store.SetJobCompletedAsync(jobId, completed: false, TimeSpan.FromSeconds(15));

        var result = await _store.IsJobCompletedAsync(jobId);

        Assert.False(result);
    }

    [Fact]
    public async Task JobState_UnknownJob_ReturnsNull()
    {
        var result = await _store.IsJobCompletedAsync("unknown-job-id");

        Assert.Null(result);
    }

    [Fact]
    public async Task JobState_ExpiredEntry_ReturnsNull()
    {
        const string jobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
        await _store.SetJobCompletedAsync(jobId, completed: false, TimeSpan.Zero);

        var result = await _store.IsJobCompletedAsync(jobId);

        Assert.Null(result);
    }

    // --- Clear ---

    [Fact]
    public async Task Clear_RemovesAllEntries()
    {
        const string metaKey = "job:abc:details";
        const string jobId = "abc";

        await _store.SetMetadataAsync(metaKey, "{}", TimeSpan.FromHours(1));
        await _store.SetJobCompletedAsync(jobId, true, TimeSpan.FromHours(1));

        await _store.ClearAsync();

        Assert.Null(await _store.GetMetadataAsync(metaKey));
        Assert.Null(await _store.IsJobCompletedAsync(jobId));
    }

    [Fact]
    public async Task Clear_RemovesArtifactFiles()
    {
        const string key = "job:abc:wi:test:console";
        await _store.SetArtifactAsync(key, new MemoryStream(new byte[] { 1, 2, 3 }));

        // Verify file exists before clear
        var beforeClear = await _store.GetArtifactAsync(key);
        Assert.NotNull(beforeClear);
        beforeClear!.Dispose();

        await _store.ClearAsync();

        var afterClear = await _store.GetArtifactAsync(key);
        Assert.Null(afterClear);
    }

    // --- Status ---

    [Fact]
    public async Task GetStatus_EmptyStore_ReturnsZeroCounts()
    {
        var status = await _store.GetStatusAsync();

        Assert.Equal(0, status.MetadataEntryCount);
        Assert.Equal(0, status.ArtifactFileCount);
        Assert.Null(status.OldestEntry);
        Assert.Null(status.NewestEntry);
    }

    [Fact]
    public async Task GetStatus_WithEntries_ReportsCorrectCounts()
    {
        await _store.SetMetadataAsync("job:a:details", "{}", TimeSpan.FromHours(1));
        await _store.SetMetadataAsync("job:b:details", "{}", TimeSpan.FromHours(1));

        var status = await _store.GetStatusAsync();

        Assert.Equal(2, status.MetadataEntryCount);
        Assert.NotNull(status.OldestEntry);
        Assert.NotNull(status.NewestEntry);
    }

    [Fact]
    public async Task GetStatus_ReportsMaxSizeBytes()
    {
        var status = await _store.GetStatusAsync();

        Assert.Equal(_opts.MaxSizeBytes, status.MaxSizeBytes);
    }

    // =========================================================================
    // L-CACHE-7: Eviction — TTL expiry + LRU when over max
    // =========================================================================

    [Fact]
    public async Task EvictExpired_RemovesExpiredMetadata()
    {
        // Set entry with zero TTL (already expired)
        await _store.SetMetadataAsync("job:old:details", "{\"stale\":true}", TimeSpan.Zero);
        // Set entry with long TTL (still valid)
        await _store.SetMetadataAsync("job:fresh:details", "{\"fresh\":true}", TimeSpan.FromHours(4));

        await _store.EvictExpiredAsync();

        Assert.Null(await _store.GetMetadataAsync("job:old:details"));
        Assert.NotNull(await _store.GetMetadataAsync("job:fresh:details"));
    }

    [Fact]
    public async Task EvictExpired_RemovesExpiredJobState()
    {
        await _store.SetJobCompletedAsync("old-job", false, TimeSpan.Zero);
        await _store.SetJobCompletedAsync("fresh-job", true, TimeSpan.FromHours(4));

        await _store.EvictExpiredAsync();

        Assert.Null(await _store.IsJobCompletedAsync("old-job"));
        Assert.True(await _store.IsJobCompletedAsync("fresh-job"));
    }

    [Fact]
    public async Task LruEviction_WhenOverMaxSize_RemovesLeastRecentlyUsed()
    {
        // Use a very small max size to trigger LRU eviction
        var tinyDir = Path.Combine(Path.GetTempPath(), $"hlx-lru-{Guid.NewGuid():N}");
        var tinyOpts = new CacheOptions { CacheRoot = tinyDir, MaxSizeBytes = 100 };
        using var tinyStore = new SqliteCacheStore(tinyOpts);
        try
        {
            // Write artifacts that exceed the max size
            var largeContent = new byte[60];
            Array.Fill(largeContent, (byte)'A');

            await tinyStore.SetArtifactAsync("job:a:wi:test:file:old.bin", new MemoryStream(largeContent));
            // Write a second file — total exceeds 100 bytes → LRU eviction should fire
            await tinyStore.SetArtifactAsync("job:a:wi:test:file:new.bin", new MemoryStream(largeContent));

            // After writing the second artifact, total exceeds 100 bytes → LRU eviction should fire
            var status = await tinyStore.GetStatusAsync();
            Assert.True(status.TotalSizeBytes <= tinyOpts.MaxSizeBytes,
                $"Total size {status.TotalSizeBytes} should be <= max {tinyOpts.MaxSizeBytes} after LRU eviction");
        }
        finally
        {
            tinyStore.Dispose();
            try { Directory.Delete(tinyDir, recursive: true); } catch { }
        }
    }

    // =========================================================================
    // L-CACHE-8: Schema creation idempotent
    // =========================================================================

    [Fact]
    public async Task SchemaCreation_OpenTwice_NoErrors()
    {
        // Opening two SqliteCacheStore instances on the same directory should not throw.
        var sharedDir = Path.Combine(Path.GetTempPath(), $"hlx-schema-{Guid.NewGuid():N}");
        try
        {
            var fileOpts = new CacheOptions { CacheRoot = sharedDir };
            using var store1 = new SqliteCacheStore(fileOpts);
            using var store2 = new SqliteCacheStore(fileOpts); // second open — must not throw

            // Verify both can operate
            await store1.SetMetadataAsync("job:key1:details", "{}", TimeSpan.FromHours(1));
            var result = await store2.GetMetadataAsync("job:key1:details");
            Assert.Equal("{}", result);
        }
        finally
        {
            try { Directory.Delete(sharedDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SchemaCreation_TablesCreatedAutomatically()
    {
        // Verify that a freshly constructed store can perform all operations
        await _store.SetMetadataAsync("job:test:details", "{}", TimeSpan.FromMinutes(5));
        var result = await _store.GetMetadataAsync("job:test:details");
        Assert.Equal("{}", result);

        await _store.SetJobCompletedAsync("j1", true, TimeSpan.FromMinutes(5));
        Assert.True(await _store.IsJobCompletedAsync("j1"));

        await _store.SetArtifactAsync("job:test:wi:w1:console", new MemoryStream(new byte[] { 42 }));
        var artifact = await _store.GetArtifactAsync("job:test:wi:w1:console");
        Assert.NotNull(artifact);
        artifact!.Dispose();
    }

    // =========================================================================
    // L-CACHE-9: Startup maintenance lifecycle (lewing/helix.mcp#129)
    //
    // These tests assert observable end-state reachable only via the internal,
    // awaitable `StartupMaintenance` task (InternalsVisibleTo HelixTool.Tests) — never
    // scheduling. No Task.Delay/Thread.Sleep/SpinWait, and no assertion about which
    // outcome a disposal race produced.
    // =========================================================================

    [Fact]
    public async Task StartupMaintenance_ZeroTtlRowWrittenAfterConstruction_Survives()
    {
        // Regression, exact: the startup pass evicts only what was already stale when
        // the store was constructed. A TimeSpan.Zero row written *after* construction
        // must never be a candidate, on any platform, regardless of scheduling.
        const string key = "job:just-written:details";
        await _store.SetMetadataAsync(key, "{\"fresh\":true}", TimeSpan.Zero);

        await _store.StartupMaintenance;

        // GetMetadataAsync itself re-evaluates the TTL at call time, so a TimeSpan.Zero
        // row always reads back as expired via the public API — the row's presence in
        // the table is the only way to observe whether the startup pass deleted it.
        Assert.True(await MetadataRowExistsAsync(_opts, key));
    }

    [Fact]
    public async Task StartupMaintenance_RowExpiredBeforeConstruction_IsRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hlx-startup-expired-{Guid.NewGuid():N}");
        var opts = new CacheOptions { CacheRoot = dir };
        const string key = "job:already-stale:details";
        try
        {
            using (var seeder = new SqliteCacheStore(opts))
            {
                await seeder.SetMetadataAsync(key, "{\"stale\":true}", TimeSpan.FromHours(1));
                await seeder.StartupMaintenance;
            }

            // Backdate directly so the row is already expired before the next store's
            // constructor pins its cutoff — proving §2.2 evicts pre-existing staleness.
            await BackdateMetadataExpiryAsync(opts, key, expiredBy: TimeSpan.FromHours(1));

            using var store = new SqliteCacheStore(opts);
            await store.StartupMaintenance;

            Assert.False(await MetadataRowExistsAsync(opts, key));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* cleanup best-effort */ }
        }
    }

    [Fact]
    public async Task StartupMaintenance_DoesNotWeakenExplicitEviction_ZeroTtlRowStillRemoved()
    {
        // Proves the public EvictExpiredAsync(ct) contract is unchanged: even after
        // startup maintenance has already completed using its pinned construction-time
        // cutoff, an explicit call still evaluates UtcNow at call time and removes a
        // just-written TimeSpan.Zero row.
        await _store.StartupMaintenance;

        const string key = "job:explicit-evict:details";
        await _store.SetMetadataAsync(key, "{\"stale\":true}", TimeSpan.Zero);

        await _store.EvictExpiredAsync();

        Assert.False(await MetadataRowExistsAsync(_opts, key));
    }

    private static string MetadataDbPath(CacheOptions opts) => Path.Combine(opts.GetEffectiveCacheRoot(), "cache.db");

    private static async Task InsertRawMetadataAsync(CacheOptions opts, string cacheKey, string value)
    {
        await using var conn = new SqliteConnection($"Data Source={MetadataDbPath(opts)};Pooling=False");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        var now = DateTimeOffset.UtcNow;
        cmd.CommandText = """
            INSERT OR REPLACE INTO cache_metadata (cache_key, json_value, created_at, expires_at, job_id)
            VALUES (@key, @value, @created, @expires, @jobId);
            """;
        cmd.Parameters.AddWithValue("@key", cacheKey);
        cmd.Parameters.AddWithValue("@value", value);
        cmd.Parameters.AddWithValue("@created", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@expires", now.AddHours(1).ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@jobId", "legacy");
        await cmd.ExecuteNonQueryAsync();
    }

    private static string CreateAsciiPayloadWithNul(int byteCount, string nulPosition)
    {
        if (byteCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(byteCount));

        var chars = Enumerable.Repeat('X', byteCount).ToArray();
        var nulIndex = nulPosition switch
        {
            "start" => 0,
            "middle" => byteCount / 2,
            "end" => byteCount - 1,
            _ => throw new ArgumentOutOfRangeException(nameof(nulPosition), nulPosition, null)
        };
        chars[nulIndex] = '\0';
        return new string(chars);
    }

    private static async Task<bool> MetadataRowExistsAsync(CacheOptions opts, string cacheKey)
    {
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={MetadataDbPath(opts)};Pooling=False");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM cache_metadata WHERE cache_key = @key;";
        cmd.Parameters.AddWithValue("@key", cacheKey);
        var count = Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        return count > 0;
    }

    private static async Task BackdateMetadataExpiryAsync(CacheOptions opts, string cacheKey, TimeSpan expiredBy)
    {
        var expiredAt = (DateTimeOffset.UtcNow - expiredBy).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={MetadataDbPath(opts)};Pooling=False");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE cache_metadata SET expires_at = @expires WHERE cache_key = @key;";
        cmd.Parameters.AddWithValue("@expires", expiredAt);
        cmd.Parameters.AddWithValue("@key", cacheKey);
        var rows = cmd.ExecuteNonQuery();
        if (rows != 1)
            throw new InvalidOperationException(
                $"Expected to backdate exactly one row for '{cacheKey}', but updated {rows}.");
    }
}

// =========================================================================
// Eval mode integration tests for SqliteCacheStore.
// Seeding uses a normal (non-eval) writer against a parent dir so the DB
// lands at  parentDir/public/cache.db = snapshotDir/cache.db.
// The eval store opens snapshotDir directly (EvalMode bypasses the /public suffix).
// =========================================================================

public class SqliteCacheStoreEvalModeTests : IDisposable
{
    // _parentDir:   normal-mode CacheRoot  → effective root = _parentDir/public
    // _snapshotDir: eval-mode  CacheRoot   → effective root = _snapshotDir  (no suffix)
    // Both resolve to the same physical cache.db.
    private readonly string _parentDir;
    private readonly string _snapshotDir; // = _parentDir/public

    public SqliteCacheStoreEvalModeTests()
    {
        _parentDir = Path.Combine(Path.GetTempPath(), $"hlx-eval-{Guid.NewGuid():N}");
        _snapshotDir = Path.Combine(_parentDir, "public");
        Directory.CreateDirectory(_snapshotDir);
    }

    public void Dispose()
    {
        CacheTestCleanup.DeleteRoot(_parentDir);
    }

    // Writer: normal mode, CacheRoot = _parentDir → DB at _parentDir/public/cache.db = _snapshotDir/cache.db
    private SqliteCacheStore CreateWriterStore()
        => new(new CacheOptions { CacheRoot = _parentDir, EvalMode = false });

    // Eval store: EvalMode, CacheRoot = _snapshotDir → DB at _snapshotDir/cache.db (same path)
    private SqliteCacheStore OpenEvalStore()
        => new(new CacheOptions { CacheRoot = _snapshotDir, EvalMode = true });

    private string DbPath => Path.Combine(_snapshotDir, "cache.db");

    // Staging root for expired-row seeding. Deliberately distinct from _parentDir so the writer
    // store never resolves to _snapshotDir; see ExpiredSnapshot for why that separation matters.
    private string StagingCacheRoot => Path.Combine(_parentDir, "live");

    private Task SeedExpiredSnapshotAsync(
        Func<SqliteCacheStore, Task> seedAsync,
        string[]? metadataKeys = null,
        string[]? jobIds = null)
        => ExpiredSnapshot.CreateAsync(StagingCacheRoot, _snapshotDir, seedAsync, metadataKeys, jobIds);

    // =========================================================================
    // TTL bypass
    // =========================================================================

    [Fact]
    public async Task EvalMode_Metadata_ExpiredEntry_ReturnsValue()
    {
        const string key = "job:abc123:details";
        const string json = "{\"Name\":\"expired-job\"}";
        await SeedExpiredSnapshotAsync(
            writer => writer.SetMetadataAsync(key, json, ExpiredSnapshot.SeedTtl),
            metadataKeys: [key]);

        using var evalStore = OpenEvalStore();
        var result = await evalStore.GetMetadataAsync(key);

        Assert.Equal(json, result);
    }

    [Fact]
    public async Task NormalMode_Metadata_ExpiredEntry_ReturnsNull()
    {
        // Regression: normal mode must still honour TTL.
        using var store = CreateWriterStore();
        await store.SetMetadataAsync("job:abc123:details", "{}", TimeSpan.Zero);

        Assert.Null(await store.GetMetadataAsync("job:abc123:details"));
    }

    [Fact]
    public async Task EvalMode_JobState_ExpiredEntry_ReturnsValue()
    {
        const string jobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
        await SeedExpiredSnapshotAsync(
            writer => writer.SetJobCompletedAsync(jobId, completed: true, ExpiredSnapshot.SeedTtl),
            jobIds: [jobId]);

        using var evalStore = OpenEvalStore();
        var result = await evalStore.IsJobCompletedAsync(jobId);

        Assert.True(result);
    }

    [Fact]
    public async Task NormalMode_JobState_ExpiredEntry_ReturnsNull()
    {
        using var store = CreateWriterStore();
        const string jobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
        await store.SetJobCompletedAsync(jobId, completed: false, TimeSpan.Zero);

        Assert.Null(await store.IsJobCompletedAsync(jobId));
    }

    // =========================================================================
    // EvictExpiredAsync is a no-op in eval mode
    // =========================================================================

    [Fact]
    public async Task EvalMode_EvictExpired_IsNoOp_ExpiredEntriesRemain()
    {
        const string key = "job:old123:details";
        const string jobId = "old-job-id";
        await SeedExpiredSnapshotAsync(
            async writer =>
            {
                await writer.SetMetadataAsync(key, "{\"stale\":true}", ExpiredSnapshot.SeedTtl);
                await writer.SetJobCompletedAsync(jobId, true, ExpiredSnapshot.SeedTtl);
            },
            metadataKeys: [key],
            jobIds: [jobId]);

        using var evalStore = OpenEvalStore();
        await evalStore.EvictExpiredAsync();

        // Both entries must survive the no-op eviction.
        Assert.NotNull(await evalStore.GetMetadataAsync(key));
        Assert.True(await evalStore.IsJobCompletedAsync(jobId));
    }

    [Fact]
    public async Task NormalMode_EvictExpired_RemovesExpiredRows()
    {
        // Regression: normal store still evicts expired rows.
        using var store = CreateWriterStore();
        await store.SetMetadataAsync("job:abc:details", "{}", TimeSpan.Zero);
        await store.EvictExpiredAsync();

        Assert.Null(await store.GetMetadataAsync("job:abc:details"));
    }

    // =========================================================================
    // Eval mode writes are no-ops (snapshot is read-only)
    // =========================================================================

    [Fact]
    public async Task EvalMode_SetMetadata_IsNoOp_DoesNotPersist()
    {
        // Seed a valid entry first.
        using var writer = CreateWriterStore();
        const string key = "job:abc123:details";
        await writer.SetMetadataAsync(key, "{\"original\":true}", TimeSpan.FromHours(4));
        writer.Dispose();

        // In eval mode, SetMetadataAsync must not overwrite.
        using var evalStore = OpenEvalStore();
        await evalStore.SetMetadataAsync(key, "{\"tampered\":true}", TimeSpan.FromHours(4));
        var result = await evalStore.GetMetadataAsync(key);

        Assert.Contains("original", result!);
        Assert.DoesNotContain("tampered", result!);
    }

    [Fact]
    public async Task EvalMode_SetJobCompleted_IsNoOp_DoesNotPersist()
    {
        using var writer = CreateWriterStore();
        const string jobId = "job-abc-123";
        await writer.SetJobCompletedAsync(jobId, completed: true, TimeSpan.FromHours(4));
        writer.Dispose();

        using var evalStore = OpenEvalStore();
        await evalStore.SetJobCompletedAsync(jobId, completed: false, TimeSpan.FromHours(4));
        var result = await evalStore.IsJobCompletedAsync(jobId);

        // Original (true) must win — the write was discarded.
        Assert.True(result);
    }

    // =========================================================================
    // Artifact read does NOT update last_accessed in eval mode
    // =========================================================================

    [Fact]
    public async Task EvalMode_ArtifactRead_DoesNotMutateLastAccessed()
    {
        // Seed an artifact via writer.
        using var writer = CreateWriterStore();
        const string key = "job:abc123:wi:test-wi:console";
        using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("log"));
        await writer.SetArtifactAsync(key, content);
        writer.Dispose();

        // Force a known old timestamp directly in the DB.
        const string oldTimestamp = "2020-01-01T00:00:00.0000000+00:00";
        await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE cache_artifacts SET last_accessed = @ts WHERE cache_key = @key;";
            cmd.Parameters.AddWithValue("@ts", oldTimestamp);
            cmd.Parameters.AddWithValue("@key", key);
            cmd.ExecuteNonQuery();
        }

        // Read via eval store.
        using var evalStore = OpenEvalStore();
        using var stream = await evalStore.GetArtifactAsync(key);
        Assert.NotNull(stream);
        stream!.Dispose();
        evalStore.Dispose();

        // Verify last_accessed was NOT updated.
        string? lastAccessed;
        await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT last_accessed FROM cache_artifacts WHERE cache_key = @key;";
            cmd.Parameters.AddWithValue("@key", key);
            lastAccessed = cmd.ExecuteScalar() as string;
        }

        Assert.Equal(oldTimestamp, lastAccessed);
    }

    // =========================================================================
    // Schema mismatch: eval mode throws instead of destructive migration
    // =========================================================================

    [Fact]
    public void EvalMode_WrongSchemaVersion_ThrowsInvalidOperationException()
    {
        // Create a DB with wrong user_version=99.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=99;";
            cmd.ExecuteNonQuery();
        }

        var opts = new CacheOptions { CacheRoot = _snapshotDir, EvalMode = true };
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpectedStore = new SqliteCacheStore(opts);
        });
        Assert.Contains("schema", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NormalMode_WrongSchemaVersion_MigratesDestructively_NoException()
    {
        // Normal mode drops and recreates — must not throw.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=99;";
            cmd.ExecuteNonQuery();
        }

        using var store = CreateWriterStore();
        // Must be usable after silent migration.
        await store.SetMetadataAsync("job:k:details", "{}", TimeSpan.FromHours(1));
        Assert.NotNull(await store.GetMetadataAsync("job:k:details"));
    }

    // =========================================================================
    // WAL/SHM cleanup on open in eval mode
    // =========================================================================

    [Fact]
    public async Task EvalMode_AfterWriterClose_DataReadableInEvalMode()
    {
        // Seed a valid DB via writer (establishes WAL mode; WAL/SHM files may or may not
        // remain after the writer disposes, depending on SQLite checkpoint behaviour).
        using (var writer = CreateWriterStore())
        {
            await writer.SetMetadataAsync("job:x:details", "{}", TimeSpan.FromHours(4));
        }

        // Open in eval mode: must not throw and must expose the committed data.
        // SQLite Mode=ReadOnly follows any valid WAL frames without checkpointing or deleting them.
        using var evalStore = OpenEvalStore();

        Assert.NotNull(await evalStore.GetMetadataAsync("job:x:details"));
    }

    // =========================================================================
    // Startup maintenance lifecycle (lewing/helix.mcp#129) — eval mode
    // =========================================================================

    [Fact]
    public async Task EvalMode_StartupMaintenance_IsAlreadyCompletedOnConstruction()
    {
        using var writer = CreateWriterStore();
        await writer.SetMetadataAsync("job:eval-startup:details", "{}", TimeSpan.FromHours(1));
        writer.Dispose();

        using var evalStore = OpenEvalStore();

        // Eval mode starts no task at all; the constructor assigns Task.CompletedTask,
        // so it is already completed the instant the constructor returns.
        Assert.True(evalStore.StartupMaintenance.IsCompleted);
    }

    [Fact]
    public async Task EvalMode_OpenEvictDispose_DatabaseUnchanged_NoWalOrShmSidecars()
    {
        // Seed via the snapshot-export path, then force the copy to a clean, non-WAL
        // journal mode — the "snapshot single-link requirement" from §2.6 that eval mode
        // must preserve, and what production's in-memory-serialize export path (see
        // SnapshotExporter.EnsureNoDatabaseSidecars) guarantees for real snapshots.
        // SqliteConnection.BackupDatabase copies the source's persisted journal_mode
        // setting into the destination file header, so without this the copy would still
        // be WAL-tagged: any subsequent connection, even ReadOnly, would then be entitled
        // to materialize a -wal/-shm pair to correctly honor that header setting — an
        // SQLite/OS mechanic unrelated to whether this store mutates anything, and not
        // representative of what a real exported snapshot looks like on disk.
        const string key = "job:eval-immutable:details";
        await SeedExpiredSnapshotAsync(writer => writer.SetMetadataAsync(key, "{}", TimeSpan.FromHours(1)));

        var dbPath = DbPath;
        var walPath = dbPath + "-wal";
        var shmPath = dbPath + "-shm";

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
               {
                   DataSource = dbPath,
                   Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                   Pooling = false
               }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=DELETE;";
            Assert.Equal("delete", (string)cmd.ExecuteScalar()!);
        }

        Assert.False(File.Exists(walPath), "Precondition: snapshot must start with no -wal sidecar.");
        Assert.False(File.Exists(shmPath), "Precondition: snapshot must start with no -shm sidecar.");

        var beforeLength = new FileInfo(dbPath).Length;
        var beforeWrite = File.GetLastWriteTimeUtc(dbPath);

        using (var evalStore = OpenEvalStore())
        {
            Assert.True(evalStore.StartupMaintenance.IsCompleted);

            await evalStore.GetMetadataAsync(key);
            await evalStore.EvictExpiredAsync();
        }

        Assert.Equal(beforeLength, new FileInfo(dbPath).Length);
        Assert.Equal(beforeWrite, File.GetLastWriteTimeUtc(dbPath));
        Assert.False(File.Exists(walPath));
        Assert.False(File.Exists(shmPath));
    }
}
