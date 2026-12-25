using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ModBridge.Memory;

/// <summary>
/// Formato SQLite: um banco por projeto (<see cref="MemoryOptions.DatabasePath"/>), tabelas <c>memories</c>, <c>facts</c>,
/// <c>episodes</c> e <c>relationships</c> com chave (mundo, nome) em minúsculas. Cada gravação substitui a memória inteira
/// numa transação. Conexões sem pool (o arquivo fica livre entre as operações).
/// </summary>
internal sealed class SqliteMemoryBackend : IMemoryBackend
{
    /// <summary>Versão do esquema (<c>PRAGMA user_version</c>).</summary>
    public const int SchemaVersion = 1;

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS memories (
            world_key TEXT NOT NULL,
            name_key TEXT NOT NULL,
            world TEXT NOT NULL,
            name TEXT NOT NULL,
            summary TEXT NULL,
            next_episode_id INTEGER NOT NULL DEFAULT 1,
            updated_at TEXT NULL,
            PRIMARY KEY (world_key, name_key)
        );
        CREATE TABLE IF NOT EXISTS facts (
            world_key TEXT NOT NULL,
            name_key TEXT NOT NULL,
            fact_key TEXT NOT NULL,
            fact_name TEXT NOT NULL,
            fact_value TEXT NOT NULL,
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (world_key, name_key, fact_key)
        );
        CREATE TABLE IF NOT EXISTS episodes (
            world_key TEXT NOT NULL,
            name_key TEXT NOT NULL,
            id INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            content TEXT NOT NULL,
            kind TEXT NULL,
            about TEXT NULL,
            importance REAL NOT NULL,
            source TEXT NULL,
            game_day INTEGER NULL,
            PRIMARY KEY (world_key, name_key, id)
        );
        CREATE TABLE IF NOT EXISTS relationships (
            world_key TEXT NOT NULL,
            name_key TEXT NOT NULL,
            who_key TEXT NOT NULL,
            who TEXT NOT NULL,
            affinity REAL NOT NULL,
            meetings INTEGER NOT NULL,
            first_seen TEXT NULL,
            last_seen TEXT NULL,
            notes TEXT NULL,
            PRIMARY KEY (world_key, name_key, who_key)
        );
        """;

    private static readonly string[] s_childTables = ["facts", "episodes", "relationships"];

    private readonly string _path;
    private readonly string _connectionString;

    public SqliteMemoryBackend(string databasePath)
    {
        _path = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string Location => _path;

    public MemoryData? Load(string world, string name)
    {
        using var connection = Open(create: false);
        if (connection is null)
        {
            return null;
        }

        var worldKey = MemoryNames.KeyPart(world);
        var nameKey = MemoryNames.KeyPart(name);
        MemoryData data;
        using (var command = Command(connection, null,
                   "SELECT world, name, summary, next_episode_id, updated_at FROM memories WHERE world_key = $w AND name_key = $n",
                   worldKey, nameKey))
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }

            data = new MemoryData
            {
                World = reader.GetString(0),
                Name = reader.GetString(1),
                Summary = reader.IsDBNull(2) ? null : reader.GetString(2),
                NextEpisodeId = reader.GetInt64(3),
                UpdatedAt = ReadTime(reader, 4),
            };
        }

        using (var command = Command(connection, null,
                   "SELECT fact_name, fact_value FROM facts WHERE world_key = $w AND name_key = $n ORDER BY position, fact_key",
                   worldKey, nameKey))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                data.Facts.Add(new KeyValuePair<string, JsonElement>(reader.GetString(0), ParseValue(reader.GetString(1))));
            }
        }

        using (var command = Command(connection, null,
                   "SELECT id, created_at, content, kind, about, importance, source, game_day FROM episodes "
                   + "WHERE world_key = $w AND name_key = $n ORDER BY id",
                   worldKey, nameKey))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                data.Episodes.Add(new MemoryEpisode(
                    reader.GetInt64(0),
                    ReadTime(reader, 1) ?? DateTimeOffset.UnixEpoch,
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    ReadList(reader, 4),
                    reader.GetDouble(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7)));
            }
        }

        using (var command = Command(connection, null,
                   "SELECT who, affinity, meetings, first_seen, last_seen, notes FROM relationships "
                   + "WHERE world_key = $w AND name_key = $n ORDER BY who_key",
                   worldKey, nameKey))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                data.Relationships.Add(new Relationship(
                    reader.GetString(0),
                    Math.Clamp(reader.GetDouble(1), -1, 1),
                    (int)Math.Clamp(reader.GetInt64(2), 0, int.MaxValue),
                    ReadTime(reader, 3),
                    ReadTime(reader, 4),
                    ReadList(reader, 5)));
            }
        }

        data.Normalize();
        return data;
    }

    public void Save(MemoryData data)
    {
        using var connection = Open(create: true)!;
        using var transaction = connection.BeginTransaction();
        var worldKey = MemoryNames.KeyPart(data.World);
        var nameKey = MemoryNames.KeyPart(data.Name);

        using (var upsert = Command(connection, transaction,
                   "INSERT INTO memories (world_key, name_key, world, name, summary, next_episode_id, updated_at) "
                   + "VALUES ($w, $n, $world, $name, $summary, $next, $updated) "
                   + "ON CONFLICT (world_key, name_key) DO UPDATE SET world = excluded.world, name = excluded.name, "
                   + "summary = excluded.summary, next_episode_id = excluded.next_episode_id, updated_at = excluded.updated_at",
                   worldKey, nameKey))
        {
            upsert.Parameters.AddWithValue("$world", data.World);
            upsert.Parameters.AddWithValue("$name", data.Name);
            upsert.Parameters.AddWithValue("$summary", (object?)data.Summary ?? DBNull.Value);
            upsert.Parameters.AddWithValue("$next", data.NextEpisodeId);
            upsert.Parameters.AddWithValue("$updated", TimeValue(data.UpdatedAt));
            upsert.ExecuteNonQuery();
        }

        DeleteChildren(connection, transaction, worldKey, nameKey);

        using (var insert = Command(connection, transaction,
                   "INSERT OR REPLACE INTO facts (world_key, name_key, fact_key, fact_name, fact_value, position) "
                   + "VALUES ($w, $n, $key, $fact, $value, $position)",
                   worldKey, nameKey))
        {
            var key = insert.Parameters.Add("$key", SqliteType.Text);
            var fact = insert.Parameters.Add("$fact", SqliteType.Text);
            var value = insert.Parameters.Add("$value", SqliteType.Text);
            var position = insert.Parameters.Add("$position", SqliteType.Integer);
            var index = 0;
            foreach (var (name, element) in data.Facts)
            {
                key.Value = MemoryNames.KeyPart(name);
                fact.Value = name;
                value.Value = element.GetRawText();
                position.Value = index++;
                insert.ExecuteNonQuery();
            }
        }

        using (var insert = Command(connection, transaction,
                   "INSERT OR REPLACE INTO episodes (world_key, name_key, id, created_at, content, kind, about, importance, source, game_day) "
                   + "VALUES ($w, $n, $id, $time, $content, $kind, $about, $importance, $source, $day)",
                   worldKey, nameKey))
        {
            var id = insert.Parameters.Add("$id", SqliteType.Integer);
            var time = insert.Parameters.Add("$time", SqliteType.Text);
            var content = insert.Parameters.Add("$content", SqliteType.Text);
            var kind = insert.Parameters.Add("$kind", SqliteType.Text);
            var about = insert.Parameters.Add("$about", SqliteType.Text);
            var importance = insert.Parameters.Add("$importance", SqliteType.Real);
            var source = insert.Parameters.Add("$source", SqliteType.Text);
            var day = insert.Parameters.Add("$day", SqliteType.Integer);
            foreach (var e in data.Episodes)
            {
                id.Value = e.Id;
                time.Value = TimeValue(e.Time);
                content.Value = e.Text;
                kind.Value = (object?)e.Kind ?? DBNull.Value;
                about.Value = e.About.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(e.About.ToArray());
                importance.Value = e.Importance;
                source.Value = (object?)e.Source ?? DBNull.Value;
                day.Value = e.GameDay is { } gameDay ? gameDay : DBNull.Value;
                insert.ExecuteNonQuery();
            }
        }

        using (var insert = Command(connection, transaction,
                   "INSERT OR REPLACE INTO relationships (world_key, name_key, who_key, who, affinity, meetings, first_seen, last_seen, notes) "
                   + "VALUES ($w, $n, $whoKey, $who, $affinity, $meetings, $first, $last, $notes)",
                   worldKey, nameKey))
        {
            var whoKey = insert.Parameters.Add("$whoKey", SqliteType.Text);
            var who = insert.Parameters.Add("$who", SqliteType.Text);
            var affinity = insert.Parameters.Add("$affinity", SqliteType.Real);
            var meetings = insert.Parameters.Add("$meetings", SqliteType.Integer);
            var first = insert.Parameters.Add("$first", SqliteType.Text);
            var last = insert.Parameters.Add("$last", SqliteType.Text);
            var notes = insert.Parameters.Add("$notes", SqliteType.Text);
            foreach (var r in data.Relationships)
            {
                whoKey.Value = MemoryNames.KeyPart(r.Who);
                who.Value = r.Who;
                affinity.Value = r.Affinity;
                meetings.Value = r.Meetings;
                first.Value = TimeValue(r.FirstSeen);
                last.Value = TimeValue(r.LastSeen);
                notes.Value = r.Notes.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(r.Notes.ToArray());
                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public bool Delete(string world, string name)
    {
        using var connection = Open(create: false);
        if (connection is null)
        {
            return false;
        }

        using var transaction = connection.BeginTransaction();
        var worldKey = MemoryNames.KeyPart(world);
        var nameKey = MemoryNames.KeyPart(name);
        DeleteChildren(connection, transaction, worldKey, nameKey);
        int removed;
        using (var command = Command(connection, transaction, "DELETE FROM memories WHERE world_key = $w AND name_key = $n", worldKey, nameKey))
        {
            removed = command.ExecuteNonQuery();
        }

        transaction.Commit();
        return removed > 0;
    }

    public IReadOnlyList<MemoryInfo> List()
    {
        var result = new List<MemoryInfo>();
        using var connection = Open(create: false);
        if (connection is null)
        {
            return result;
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.world, m.name, m.summary, m.updated_at,
                (SELECT COUNT(*) FROM facts f WHERE f.world_key = m.world_key AND f.name_key = m.name_key),
                (SELECT COUNT(*) FROM episodes e WHERE e.world_key = m.world_key AND e.name_key = m.name_key),
                (SELECT COUNT(*) FROM relationships r WHERE r.world_key = m.world_key AND r.name_key = m.name_key)
            FROM memories m
            ORDER BY m.world_key, m.name_key
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var world = reader.GetString(0);
            result.Add(new MemoryInfo(
                world,
                reader.GetString(1),
                MemoryNames.IsGlobal(world),
                (int)reader.GetInt64(4),
                (int)reader.GetInt64(5),
                (int)reader.GetInt64(6),
                !reader.IsDBNull(2) && !string.IsNullOrWhiteSpace(reader.GetString(2)),
                ReadTime(reader, 3)));
        }

        return result;
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>Abre o banco (criando o esquema). Sem <paramref name="create"/>, devolve nulo se o arquivo não existe.</summary>
    private SqliteConnection? Open(bool create)
    {
        if (!create && !File.Exists(_path))
        {
            return null;
        }

        if (create)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        }

        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = Schema;
                command.ExecuteNonQuery();
            }

            using (var version = connection.CreateCommand())
            {
                version.CommandText = "PRAGMA user_version";
                if (Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    version.CommandText = $"PRAGMA user_version = {SchemaVersion}";
                    version.ExecuteNonQuery();
                }
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, string worldKey, string nameKey)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$w", worldKey);
        command.Parameters.AddWithValue("$n", nameKey);
        return command;
    }

    private static void DeleteChildren(SqliteConnection connection, SqliteTransaction transaction, string worldKey, string nameKey)
    {
        foreach (var table in s_childTables)
        {
            using var command = Command(connection, transaction, $"DELETE FROM {table} WHERE world_key = $w AND name_key = $n", worldKey, nameKey);
            command.ExecuteNonQuery();
        }
    }

    private static object TimeValue(DateTimeOffset? time) =>
        time is { } value ? value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value;

    private static DateTimeOffset? ReadTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var text = reader.GetString(ordinal);
        if (DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    private static IReadOnlyList<string> ReadList(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(reader.GetString(ordinal)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonElement ParseValue(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Valor editado à mão fora do JSON: guarda como texto.
            return JsonSerializer.SerializeToElement(json);
        }
    }
}
