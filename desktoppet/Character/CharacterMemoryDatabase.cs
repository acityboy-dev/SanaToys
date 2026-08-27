using DesktopPet.Diagnostics;
using DesktopPet.Interaction;
using DesktopPet.Persistence;
using Microsoft.Data.Sqlite;

namespace DesktopPet.Character;

public sealed class CharacterMemoryDatabase : IAsyncDisposable
{
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly string databasePath;
    private bool initialized;
    private bool disposed;

    public CharacterMemoryDatabase(string? databasePath = null)
        => this.databasePath = databasePath ?? PetDataPaths.CharacterMemory;

    private string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Shared,
        Pooling = true
    }.ToString();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized) return;
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath) ?? PetDataPaths.Root);
            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=3000;", cancellationToken);
            await ExecuteAsync(connection, """
                CREATE TABLE IF NOT EXISTS character_state (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    affection REAL NOT NULL DEFAULT 0,
                    annoyance REAL NOT NULL DEFAULT 0,
                    trust REAL NOT NULL DEFAULT 0,
                    interaction_count INTEGER NOT NULL DEFAULT 0,
                    head_interaction_count INTEGER NOT NULL DEFAULT 0,
                    face_interaction_count INTEGER NOT NULL DEFAULT 0,
                    drag_count INTEGER NOT NULL DEFAULT 0,
                    last_seen TEXT NULL,
                    last_interaction TEXT NULL,
                    relationship_stage TEXT NOT NULL DEFAULT 'new'
                );
                INSERT OR IGNORE INTO character_state(id) VALUES(1);
                CREATE TABLE IF NOT EXISTS user_profile (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    content TEXT NOT NULL DEFAULT '',
                    updated_at TEXT NOT NULL
                );
                INSERT OR IGNORE INTO user_profile(id, content, updated_at) VALUES(1, '', '');
                CREATE TABLE IF NOT EXISTS important_memories (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    content TEXT NOT NULL,
                    importance REAL NOT NULL DEFAULT 0.5,
                    created_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS conversation_summaries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    summary TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                """, cancellationToken);
            initialized = true;
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task RecordInteractionAsync(BodyRegion region, InteractionKind kind, CancellationToken cancellationToken = default)
    {
        try
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var now = DateTimeOffset.UtcNow.ToString("O");
                var affection = kind is InteractionKind.Click or InteractionKind.DoubleClick ? .04 : .01;
                var trust = kind == InteractionKind.DragEnd ? .02 : .005;
                var head = region is BodyRegion.Head or BodyRegion.Face or BodyRegion.Cheek or BodyRegion.Hair ? 1 : 0;
                var face = region is BodyRegion.Face or BodyRegion.Cheek ? 1 : 0;
                var drag = kind == InteractionKind.DragEnd ? 1 : 0;
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE character_state SET
                        affection = MIN(100, affection + $affection),
                        trust = MIN(100, trust + $trust),
                        interaction_count = interaction_count + 1,
                        head_interaction_count = head_interaction_count + $head,
                        face_interaction_count = face_interaction_count + $face,
                        drag_count = drag_count + $drag,
                        last_seen = COALESCE(last_seen, $now),
                        last_interaction = $now,
                        relationship_stage = CASE
                            WHEN interaction_count >= 499 THEN 'bonded'
                            WHEN interaction_count >= 99 THEN 'close'
                            WHEN interaction_count >= 19 THEN 'familiar'
                            ELSE 'new'
                        END
                    WHERE id = 1;
                    """;
                command.Parameters.AddWithValue("$affection", affection);
                command.Parameters.AddWithValue("$trust", trust);
                command.Parameters.AddWithValue("$head", head);
                command.Parameters.AddWithValue("$face", face);
                command.Parameters.AddWithValue("$drag", drag);
                command.Parameters.AddWithValue("$now", now);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                writeGate.Release();
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Local character-memory update failed; interaction remains active", exception);
        }
    }

    public async Task<CharacterMemorySnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.affection, s.annoyance, s.trust, s.interaction_count,
                       s.head_interaction_count, s.face_interaction_count, s.drag_count,
                       s.last_seen, s.last_interaction, s.relationship_stage, u.content,
                       (SELECT summary FROM conversation_summaries ORDER BY id DESC LIMIT 1)
                FROM character_state s CROSS JOIN user_profile u WHERE s.id=1 AND u.id=1;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return CharacterMemorySnapshot.Empty;
            return new CharacterMemorySnapshot(
                reader.GetDouble(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), ParseDate(reader, 7), ParseDate(reader, 8),
                reader.GetString(9), NullIfBlank(reader.GetString(10)), reader.IsDBNull(11) ? null : NullIfBlank(reader.GetString(11)));
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task SaveUserProfileAsync(string content, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteWriteAsync("UPDATE user_profile SET content=$content, updated_at=$now WHERE id=1;", cancellationToken,
            ("$content", content.Trim()), ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    public async Task UpdateLastSeenAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteWriteAsync("UPDATE character_state SET last_seen=$now WHERE id=1;", cancellationToken,
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    public async Task AddImportantMemoryAsync(string content, double importance = .5, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteWriteAsync("INSERT INTO important_memories(content, importance, created_at) VALUES($content,$importance,$now);",
            cancellationToken, ("$content", content.Trim()), ("$importance", Math.Clamp(importance, 0, 1)),
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    public async Task SaveConversationSummaryAsync(string summary, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(summary)) return;
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteWriteAsync("INSERT INTO conversation_summaries(summary, created_at) VALUES($summary,$now);",
            cancellationToken, ("$summary", summary.Trim()), ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    private async Task ExecuteWriteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DateTimeOffset? ParseDate(SqliteDataReader reader, int ordinal)
        => !reader.IsDBNull(ordinal) && DateTimeOffset.TryParse(reader.GetString(ordinal), out var value) ? value : null;

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await writeGate.WaitAsync().ConfigureAwait(false);
        try { SqliteConnection.ClearAllPools(); }
        finally
        {
            writeGate.Release();
            writeGate.Dispose();
        }
    }
}
