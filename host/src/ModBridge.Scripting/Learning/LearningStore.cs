using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>Um ponto de restauração (metadados).</summary>
internal sealed record LearningSnapshotRecord(string Id, string Label, DateTimeOffset At, long Decisions, bool IncludesMotor);

/// <summary>
/// Onde o aprendizado de UM reflexo é gravado (<c>&lt;estado&gt;/aprendizado/&lt;nome&gt;/</c>): documentos (modelo,
/// estatísticas, definição), o histórico das decisões (uma linha JSON por decisão fechada) e os pontos de restauração.
/// Uma operação de cada vez (lock); erros de disco viram <see cref="IOException"/>.
/// </summary>
internal interface ILearningStore
{
    /// <summary>A pasta (JSON) ou o banco (SQLite).</summary>
    string Location { get; }

    string? ReadDocument(string name);

    void WriteDocument(string name, string json);

    /// <summary>Guarda um documento estragado de lado (não é sobrescrito); devolve onde ficou.</summary>
    string? SetAsideDocument(string name);

    /// <summary>Linhas do histórico (da mais antiga para a mais nova).</summary>
    IReadOnlyList<string> ReadHistory();

    void AppendHistory(IReadOnlyList<string> lines);

    void ReplaceHistory(IReadOnlyList<string> lines);

    /// <summary>Mantém só as <paramref name="keep"/> linhas mais novas.</summary>
    void TrimHistory(int keep);

    IReadOnlyList<LearningSnapshotRecord> ListSnapshots();

    void WriteSnapshot(LearningSnapshotRecord meta, string json, byte[]? motor);

    (string Json, byte[]? Motor)? ReadSnapshot(string id);

    bool DeleteSnapshot(string id);

    /// <summary>Apaga modelo, histórico e estatísticas (a definição e os pontos de restauração ficam).</summary>
    void DeleteLearning();
}

/// <summary>Abre os armazenamentos do aprendizado (<c>&lt;estado&gt;/aprendizado</c>).</summary>
internal static class LearningStores
{
    /// <summary>Pasta do aprendizado dentro da pasta de estado.</summary>
    public const string FolderName = "aprendizado";

    /// <summary>Arquivo com o nome original do reflexo (a pasta tem o nome saneado).</summary>
    public const string NameFile = "reflexo.txt";

    /// <summary>Banco no formato SQLite (dentro da pasta do reflexo).</summary>
    public const string DatabaseFile = "aprendizado.db";

    /// <summary><c>&lt;estado&gt;/aprendizado</c>.</summary>
    public static string Root(string stateDirectory) => Path.Combine(Path.GetFullPath(stateDirectory), FolderName);

    /// <summary>A pasta de um reflexo (nome saneado; nomes diferentes nunca caem na mesma pasta).</summary>
    public static string FolderFor(string root, string reflex) => Path.Combine(root, SafeName(reflex));

    /// <summary>Abre (sem criar nada até gravar) o armazenamento de um reflexo.</summary>
    public static ILearningStore Open(string root, string reflex, MemoryStorage storage) =>
        storage == MemoryStorage.Sqlite
            ? new SqliteLearningStore(FolderFor(root, reflex), reflex)
            : new JsonLearningStore(FolderFor(root, reflex), reflex);

    /// <summary>Os reflexos com aprendizado gravado (pelo <see cref="NameFile"/> de cada pasta).</summary>
    public static IReadOnlyList<string> ListNames(string root)
    {
        var names = new List<string>();
        if (!Directory.Exists(root))
        {
            return names;
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var file = Path.Combine(dir, NameFile);
                try
                {
                    if (File.Exists(file) && File.ReadAllText(file, Encoding.UTF8).Trim() is { Length: > 0 } name)
                    {
                        names.Add(name);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return names;
    }

    /// <summary>Nome de pasta seguro: minúsculas, letras, dígitos, <c>-</c>, <c>_</c>, <c>.</c>; com hash se algo mudou.</summary>
    public static string SafeName(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        foreach (var ch in lower)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        }

        var result = sb.ToString().Trim('.');
        if (result.Length > 60)
        {
            result = result[..60];
        }

        if (result.Length == 0 || !string.Equals(result, lower, StringComparison.Ordinal))
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lower)), 0, 4).ToLowerInvariant();
            result = (result.Length == 0 ? "reflexo" : result) + "-" + hash;
        }

        return result;
    }

    /// <summary>Id curto de ponto de restauração (data + aleatório).</summary>
    public static string NewSnapshotId() =>
        DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];

    /// <summary>Grava texto de forma atômica (<c>.tmp</c> + troca), tentando de novo se o arquivo estiver travado.</summary>
    internal static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 4)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    internal static byte[] Utf8(string text) => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
}

/// <summary>Formato JSON: <c>&lt;pasta&gt;/modelo.json</c>, <c>historico.jsonl</c>, <c>pontos/&lt;id&gt;.json</c>...</summary>
internal sealed class JsonLearningStore : ILearningStore
{
    private const string HistoryFile = "historico.jsonl";
    private const string SnapshotsFolder = "pontos";

    private readonly object _lock = new();
    private readonly string _folder;
    private readonly string _reflex;

    public JsonLearningStore(string folder, string reflex)
    {
        _folder = Path.GetFullPath(folder);
        _reflex = reflex;
    }

    public string Location => _folder;

    public string? ReadDocument(string name)
    {
        lock (_lock)
        {
            var path = DocumentPath(name);
            return Guard(() => File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null);
        }
    }

    public void WriteDocument(string name, string json)
    {
        lock (_lock)
        {
            Guard(() =>
            {
                EnsureFolder();
                LearningStores.WriteAtomic(DocumentPath(name), LearningStores.Utf8(json));
                return 0;
            });
        }
    }

    public string? SetAsideDocument(string name)
    {
        lock (_lock)
        {
            try
            {
                var path = DocumentPath(name);
                if (!File.Exists(path))
                {
                    return null;
                }

                var aside = path + ".estragado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Move(path, aside, overwrite: true);
                return aside;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public IReadOnlyList<string> ReadHistory()
    {
        lock (_lock)
        {
            var path = Path.Combine(_folder, HistoryFile);
            return Guard<IReadOnlyList<string>>(() => File.Exists(path)
                ? File.ReadAllLines(path, Encoding.UTF8).Where(l => l.Length > 0).ToList()
                : []);
        }
    }

    public void AppendHistory(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            Guard(() =>
            {
                EnsureFolder();
                var text = string.Join("\n", lines) + "\n";
                using var stream = new FileStream(Path.Combine(_folder, HistoryFile), FileMode.Append, FileAccess.Write, FileShare.Read);
                var bytes = LearningStores.Utf8(text);
                stream.Write(bytes, 0, bytes.Length);
                return 0;
            });
        }
    }

    public void ReplaceHistory(IReadOnlyList<string> lines)
    {
        lock (_lock)
        {
            Guard(() =>
            {
                EnsureFolder();
                var text = lines.Count == 0 ? string.Empty : string.Join("\n", lines) + "\n";
                LearningStores.WriteAtomic(Path.Combine(_folder, HistoryFile), LearningStores.Utf8(text));
                return 0;
            });
        }
    }

    public void TrimHistory(int keep)
    {
        var lines = ReadHistory();
        if (lines.Count > keep)
        {
            ReplaceHistory(lines.Skip(lines.Count - keep).ToList());
        }
    }

    public IReadOnlyList<LearningSnapshotRecord> ListSnapshots()
    {
        lock (_lock)
        {
            var dir = Path.Combine(_folder, SnapshotsFolder);
            if (!Directory.Exists(dir))
            {
                return [];
            }

            var list = new List<LearningSnapshotRecord>();
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                    if (ReadMeta(doc.RootElement) is { } meta)
                    {
                        list.Add(meta);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                }
            }

            return list.OrderByDescending(s => s.At).ToList();
        }
    }

    public void WriteSnapshot(LearningSnapshotRecord meta, string json, byte[]? motor)
    {
        lock (_lock)
        {
            Guard(() =>
            {
                EnsureFolder();
                var dir = Path.Combine(_folder, SnapshotsFolder);
                LearningStores.WriteAtomic(Path.Combine(dir, meta.Id + ".json"), LearningStores.Utf8(json));
                var motorPath = Path.Combine(dir, meta.Id + ".motor");
                if (motor is { Length: > 0 })
                {
                    LearningStores.WriteAtomic(motorPath, motor);
                }
                else if (File.Exists(motorPath))
                {
                    File.Delete(motorPath);
                }

                return 0;
            });
        }
    }

    public (string Json, byte[]? Motor)? ReadSnapshot(string id)
    {
        lock (_lock)
        {
            var dir = Path.Combine(_folder, SnapshotsFolder);
            var path = Path.Combine(dir, SafeId(id) + ".json");
            return Guard<(string, byte[]?)?>(() =>
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                var motorPath = Path.Combine(dir, SafeId(id) + ".motor");
                return (File.ReadAllText(path, Encoding.UTF8), File.Exists(motorPath) ? File.ReadAllBytes(motorPath) : null);
            });
        }
    }

    public bool DeleteSnapshot(string id)
    {
        lock (_lock)
        {
            var dir = Path.Combine(_folder, SnapshotsFolder);
            var path = Path.Combine(dir, SafeId(id) + ".json");
            return Guard(() =>
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                var motorPath = Path.Combine(dir, SafeId(id) + ".motor");
                if (File.Exists(motorPath))
                {
                    File.Delete(motorPath);
                }

                return true;
            });
        }
    }

    public void DeleteLearning()
    {
        lock (_lock)
        {
            Guard(() =>
            {
                foreach (var name in new[] { DocumentPath(LearningDocuments.Model), DocumentPath(LearningDocuments.Stats), Path.Combine(_folder, HistoryFile) })
                {
                    if (File.Exists(name))
                    {
                        File.Delete(name);
                    }
                }

                return 0;
            });
        }
    }

    internal static LearningSnapshotRecord? ReadMeta(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var label = root.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? string.Empty : string.Empty;
        var at = root.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String
                 && DateTimeOffset.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UnixEpoch;
        var decisions = root.TryGetProperty("decisions", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt64(out var n) ? n : 0;
        var motor = root.TryGetProperty("includesMotor", out var m) && m.ValueKind == JsonValueKind.True;
        return new LearningSnapshotRecord(id.GetString()!, label, at, decisions, motor);
    }

    private string DocumentPath(string name) => Path.Combine(_folder, name + ".json");

    private void EnsureFolder()
    {
        Directory.CreateDirectory(_folder);
        var nameFile = Path.Combine(_folder, LearningStores.NameFile);
        if (!File.Exists(nameFile))
        {
            File.WriteAllText(nameFile, _reflex, Encoding.UTF8);
        }
    }

    private static string SafeId(string id) => LearningStores.SafeName(id);

    private T Guard<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException($"aprendizado em {_folder}: {ex.Message}", ex);
        }
    }
}

/// <summary>Formato SQLite: <c>&lt;pasta&gt;/aprendizado.db</c> com as tabelas <c>documents</c>, <c>history</c> e <c>snapshots</c>.</summary>
internal sealed class SqliteLearningStore : ILearningStore
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS documents (
            name TEXT PRIMARY KEY,
            data TEXT NOT NULL,
            updated_at TEXT NULL
        );
        CREATE TABLE IF NOT EXISTS history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            data TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS snapshots (
            id TEXT PRIMARY KEY,
            label TEXT NOT NULL,
            at TEXT NOT NULL,
            decisions INTEGER NOT NULL,
            includes_motor INTEGER NOT NULL,
            data TEXT NOT NULL,
            motor BLOB NULL
        );
        """;

    private readonly object _lock = new();
    private readonly string _folder;
    private readonly string _path;
    private readonly string _reflex;
    private readonly string _connectionString;

    public SqliteLearningStore(string folder, string reflex)
    {
        _folder = Path.GetFullPath(folder);
        _path = Path.Combine(_folder, LearningStores.DatabaseFile);
        _reflex = reflex;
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

    public string? ReadDocument(string name) => Run(create: false, c =>
    {
        using var cmd = Command(c, "SELECT data FROM documents WHERE name = $name", ("$name", name));
        return cmd.ExecuteScalar() as string;
    });

    public void WriteDocument(string name, string json) => Run(create: true, c =>
    {
        using var cmd = Command(c,
            "INSERT INTO documents (name, data, updated_at) VALUES ($name, $data, $at) "
            + "ON CONFLICT (name) DO UPDATE SET data = excluded.data, updated_at = excluded.updated_at",
            ("$name", name), ("$data", json), ("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)));
        cmd.ExecuteNonQuery();
        return 0;
    });

    public string? SetAsideDocument(string name)
    {
        try
        {
            var aside = name + ".estragado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            return Run(create: false, c =>
            {
                using var cmd = Command(c, "UPDATE OR REPLACE documents SET name = $aside WHERE name = $name", ("$aside", aside), ("$name", name));
                return cmd.ExecuteNonQuery() > 0 ? $"{_path} ({aside})" : null;
            });
        }
        catch (IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> ReadHistory() => Run<IReadOnlyList<string>>(create: false, c =>
    {
        var list = new List<string>();
        using var cmd = Command(c, "SELECT data FROM history ORDER BY id");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }) ?? [];

    public void AppendHistory(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        Run(create: true, c =>
        {
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO history (data) VALUES ($data)";
            var data = cmd.Parameters.Add("$data", SqliteType.Text);
            foreach (var line in lines)
            {
                data.Value = line;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return 0;
        });
    }

    public void ReplaceHistory(IReadOnlyList<string> lines) => Run(create: true, c =>
    {
        using var tx = c.BeginTransaction();
        using (var clear = c.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM history";
            clear.ExecuteNonQuery();
        }

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO history (data) VALUES ($data)";
            var data = cmd.Parameters.Add("$data", SqliteType.Text);
            foreach (var line in lines)
            {
                data.Value = line;
                cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return 0;
    });

    public void TrimHistory(int keep) => Run(create: false, c =>
    {
        using var cmd = Command(c, "DELETE FROM history WHERE id NOT IN (SELECT id FROM history ORDER BY id DESC LIMIT $keep)", ("$keep", keep));
        cmd.ExecuteNonQuery();
        return 0;
    });

    public IReadOnlyList<LearningSnapshotRecord> ListSnapshots() => Run<IReadOnlyList<LearningSnapshotRecord>>(create: false, c =>
    {
        var list = new List<LearningSnapshotRecord>();
        using var cmd = Command(c, "SELECT id, label, at, decisions, includes_motor FROM snapshots ORDER BY at DESC");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var at = DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : DateTimeOffset.UnixEpoch;
            list.Add(new LearningSnapshotRecord(reader.GetString(0), reader.GetString(1), at, reader.GetInt64(3), reader.GetInt64(4) != 0));
        }

        return list;
    }) ?? [];

    public void WriteSnapshot(LearningSnapshotRecord meta, string json, byte[]? motor) => Run(create: true, c =>
    {
        using var cmd = Command(c,
            "INSERT OR REPLACE INTO snapshots (id, label, at, decisions, includes_motor, data, motor) VALUES ($id, $label, $at, $decisions, $motorFlag, $data, $motor)",
            ("$id", meta.Id), ("$label", meta.Label), ("$at", meta.At.ToString("O", CultureInfo.InvariantCulture)), ("$decisions", meta.Decisions),
            ("$motorFlag", meta.IncludesMotor ? 1 : 0), ("$data", json));
        cmd.Parameters.Add("$motor", SqliteType.Blob).Value = motor is { Length: > 0 } ? motor : (object)DBNull.Value;
        cmd.ExecuteNonQuery();
        return 0;
    });

    public (string Json, byte[]? Motor)? ReadSnapshot(string id) => Run<(string, byte[]?)?>(create: false, c =>
    {
        using var cmd = Command(c, "SELECT data, motor FROM snapshots WHERE id = $id", ("$id", id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return (reader.GetString(0), reader.IsDBNull(1) ? null : (byte[])reader.GetValue(1));
    });

    public bool DeleteSnapshot(string id) => Run(create: false, c =>
    {
        using var cmd = Command(c, "DELETE FROM snapshots WHERE id = $id", ("$id", id));
        return cmd.ExecuteNonQuery() > 0;
    });

    public void DeleteLearning() => Run(create: false, c =>
    {
        using var cmd = Command(c, "DELETE FROM history; DELETE FROM documents WHERE name IN ($model, $stats)",
            ("$model", LearningDocuments.Model), ("$stats", LearningDocuments.Stats));
        cmd.ExecuteNonQuery();
        return 0;
    });

    private T? Run<T>(bool create, Func<SqliteConnection, T> work)
    {
        lock (_lock)
        {
            if (!create && !File.Exists(_path))
            {
                return default;
            }

            try
            {
                Directory.CreateDirectory(_folder);
                var nameFile = Path.Combine(_folder, LearningStores.NameFile);
                if (create && !File.Exists(nameFile))
                {
                    File.WriteAllText(nameFile, _reflex, Encoding.UTF8);
                }

                using var connection = new SqliteConnection(_connectionString);
                connection.Open();
                using (var schema = connection.CreateCommand())
                {
                    schema.CommandText = Schema;
                    schema.ExecuteNonQuery();
                }

                return work(connection);
            }
            catch (Exception ex) when (ex is SqliteException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new IOException($"aprendizado em {_path}: {ex.Message}", ex);
            }
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        return cmd;
    }
}

/// <summary>Nomes dos documentos do aprendizado de um reflexo.</summary>
internal static class LearningDocuments
{
    /// <summary>Modelo (pesos, contagens, contadores).</summary>
    public const string Model = "modelo";

    /// <summary>Estatísticas (recompensa média por minuto, exploração, nível 2).</summary>
    public const string Stats = "estatisticas";

    /// <summary>A última declaração vista (ações, características, impactos, bom senso) — para o Studio com o projeto parado.</summary>
    public const string Definition = "definicao";
}
