using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace ModBridge.Mcp;

/// <summary>
/// <c>resumo_aprendizado</c>: lê (sem mudar nada) o que os reflexos aprenderam, no armazenamento descrito em
/// docs/propostas/APRENDIZADO-3-NIVEIS.md §4.8: <c>&lt;estado&gt;/aprendizado/&lt;reflexo&gt;/</c> com <c>reflexo.txt</c> (nome),
/// <c>modelo.json</c> (pesos), <c>estatisticas.json</c>, <c>definicao.json</c>, <c>historico.jsonl</c> (uma decisão por linha)
/// e <c>pontos/</c>; ou, no formato SQLite, <c>aprendizado.db</c> (tabelas <c>documents</c>, <c>history</c>,
/// <c>snapshots</c>). Leitura tolerante: o que não existir ou não for entendido é só omitido.
/// </summary>
internal static class LearningReader
{
    private const string FolderName = "aprendizado";
    private const string NameFile = "reflexo.txt";
    private const string DatabaseFile = "aprendizado.db";
    private const string HistoryFile = "historico.jsonl";
    private const string SnapshotsFolder = "pontos";
    private const int MaxHistoryBytes = 32 * 1024 * 1024;

    public static JsonObject Summarize(string stateDirectory, string? reflex, int maxWeights)
    {
        var root = Path.Combine(stateDirectory, FolderName);
        if (!Directory.Exists(root))
        {
            return new JsonObject
            {
                ["reflexos"] = new JsonArray(),
                ["mensagem"] = "Nenhum aprendizado gravado ainda (.state/aprendizado não existe): ele aparece depois que um [Reflex] do projeto roda e decide algumas vezes.",
            };
        }

        var folders = new List<(string Name, string Dir)>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                folders.Add((ReadName(dir), dir));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new JsonObject { ["erro"] = "Não deu para ler .state/aprendizado: " + ex.Message };
        }

        if (!string.IsNullOrWhiteSpace(reflex))
        {
            var wanted = reflex.Trim();
            var match = folders.FirstOrDefault(f =>
                string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(f.Dir), wanted, StringComparison.OrdinalIgnoreCase));
            if (match.Dir is null)
            {
                return new JsonObject
                {
                    ["encontrado"] = false,
                    ["mensagem"] = $"Nenhum aprendizado do reflexo '{wanted}'.",
                    ["reflexos"] = new JsonArray(folders.Select(f => (JsonNode?)JsonValue.Create(f.Name)).ToArray()),
                };
            }

            var detail = Read(match.Name, match.Dir, maxWeights, detailed: true);
            detail["encontrado"] = true;
            return detail;
        }

        var list = new JsonArray();
        foreach (var (name, dir) in folders.Take(20))
        {
            list.Add(Read(name, dir, Math.Min(maxWeights, 5), detailed: false));
        }

        return new JsonObject
        {
            ["total"] = folders.Count,
            ["reflexos"] = list,
            ["dica"] = "Para os detalhes (pesos mais fortes e últimas decisões): resumo_aprendizado(reflexo = \"nome\").",
        };
    }

    private static JsonObject Read(string name, string dir, int maxWeights, bool detailed)
    {
        var data = File.Exists(Path.Combine(dir, DatabaseFile)) ? ReadSqlite(dir) : ReadJson(dir);
        var result = new JsonObject
        {
            ["nome"] = name,
            ["formato"] = data.Format,
        };
        if (data.Error is not null)
        {
            result["erro"] = data.Error;
        }

        result["decisoes"] = data.HistoryCount;
        if (data.Documents.TryGetValue("estatisticas", out var stats) && Scalars(stats, 16) is { Count: > 0 } statsJson)
        {
            result["estatisticas"] = statsJson;
        }

        if (data.Documents.TryGetValue("modelo", out var model))
        {
            var weights = StrongestWeights(model, maxWeights);
            if (weights.Count > 0)
            {
                result["pesosMaisFortes"] = weights;
            }

            if (detailed && Bias(model) is { Count: > 0 } bias)
            {
                result["vies"] = bias;
            }
        }

        if (detailed)
        {
            if (data.Documents.TryGetValue("definicao", out var definition) && Scalars(definition, 12) is { Count: > 0 } definitionJson)
            {
                result["definicao"] = definitionJson;
            }

            var recent = new JsonArray();
            foreach (var line in data.LastDecisions)
            {
                recent.Add(DecisionSummary(line));
            }

            if (recent.Count > 0)
            {
                result["ultimasDecisoes"] = recent;
            }

            result["pontosDeRestauracao"] = data.Snapshots;
        }

        return result;
    }

    // ------------------------------------------------------------------ leitura

    private sealed record StoreData(
        string Format,
        Dictionary<string, JsonNode> Documents,
        long HistoryCount,
        IReadOnlyList<string> LastDecisions,
        int Snapshots,
        string? Error);

    private static StoreData ReadJson(string dir)
    {
        var documents = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        foreach (var name in new[] { "modelo", "estatisticas", "definicao" })
        {
            var path = Path.Combine(dir, name + ".json");
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                if (JsonNode.Parse(ReadShared(path)) is { } node)
                {
                    documents[name] = node;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                error = $"{name}.json ilegível: {ex.Message}";
            }
        }

        long count = 0;
        var last = new Queue<string>();
        var history = Path.Combine(dir, HistoryFile);
        try
        {
            if (File.Exists(history) && new FileInfo(history).Length <= MaxHistoryBytes)
            {
                foreach (var line in ReadShared(history).Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0)
                    {
                        continue;
                    }

                    count++;
                    last.Enqueue(trimmed);
                    if (last.Count > 5)
                    {
                        last.Dequeue();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error ??= "historico.jsonl ilegível: " + ex.Message;
        }

        var snapshots = 0;
        try
        {
            var folder = Path.Combine(dir, SnapshotsFolder);
            if (Directory.Exists(folder))
            {
                snapshots = Directory.EnumerateFiles(folder, "*.json").Count();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new StoreData("json", documents, count, last.ToList(), snapshots, error);
    }

    private static StoreData ReadSqlite(string dir)
    {
        var documents = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(dir, DatabaseFile);
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name, data FROM documents";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    try
                    {
                        if (JsonNode.Parse(reader.GetString(1)) is { } node)
                        {
                            documents[reader.GetString(0)] = node;
                        }
                    }
                    catch (JsonException)
                    {
                    }
                }
            }

            long count;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM history";
                count = Convert.ToInt64(command.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
            }

            var last = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT data FROM history ORDER BY id DESC LIMIT 5";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    last.Add(reader.GetString(0));
                }
            }

            last.Reverse();
            int snapshots;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM snapshots";
                snapshots = (int)Convert.ToInt64(command.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
            }

            return new StoreData("sqlite", documents, count, last, snapshots, null);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new StoreData("sqlite", documents, 0, [], 0, "aprendizado.db ilegível: " + ex.Message);
        }
    }

    private static string ReadName(string dir)
    {
        try
        {
            var file = Path.Combine(dir, NameFile);
            if (File.Exists(file) && File.ReadAllText(file, Encoding.UTF8).Trim() is { Length: > 0 } name)
            {
                return name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return Path.GetFileName(dir);
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ interpretação (tolerante)

    /// <summary>O objeto <c>weights</c> (característica → ação → {w, n}) onde quer que esteja (até 3 níveis).</summary>
    private static JsonObject? FindObject(JsonNode? node, string property, int depth = 3)
    {
        if (node is not JsonObject obj || depth < 0)
        {
            return null;
        }

        if (obj[property] is JsonObject found)
        {
            return found;
        }

        foreach (var (_, child) in obj)
        {
            if (FindObject(child, property, depth - 1) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static JsonArray StrongestWeights(JsonNode model, int max)
    {
        var cells = new List<(string Feature, string Action, double W, long N)>();
        if (FindObject(model, "weights") is { } weights)
        {
            foreach (var (feature, row) in weights)
            {
                if (row is not JsonObject actions)
                {
                    continue;
                }

                foreach (var (action, cell) in actions)
                {
                    if (Cell(cell) is { } c && c.W != 0)
                    {
                        cells.Add((feature, action, c.W, c.N));
                    }
                }
            }
        }

        var array = new JsonArray();
        foreach (var c in cells.OrderByDescending(x => Math.Abs(x.W)).ThenByDescending(x => x.N).Take(Math.Max(0, max)))
        {
            array.Add(new JsonObject
            {
                ["caracteristica"] = c.Feature,
                ["acao"] = c.Action,
                ["peso"] = Math.Round(c.W, 2),
                ["vezes"] = c.N,
            });
        }

        return array;
    }

    private static JsonObject Bias(JsonNode model)
    {
        var result = new JsonObject();
        if (FindObject(model, "bias") is { } bias)
        {
            foreach (var (action, cell) in bias)
            {
                if (Cell(cell) is { } c && c.W != 0)
                {
                    result[action] = Math.Round(c.W, 2);
                }
            }
        }

        return result;
    }

    private static (double W, long N)? Cell(JsonNode? node)
    {
        try
        {
            if (node is JsonObject obj)
            {
                var w = obj["w"] is JsonValue wv && wv.TryGetValue<double>(out var wd) && double.IsFinite(wd) ? wd : 0;
                var n = obj["n"] is JsonValue nv && nv.TryGetValue<double>(out var nd) ? (long)nd : 0;
                return (w, n);
            }

            if (node is JsonValue value && value.TryGetValue<double>(out var plain) && double.IsFinite(plain))
            {
                return (plain, 0);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
        }

        return null;
    }

    /// <summary>Os valores simples (texto, número, sim/não) do primeiro e do segundo nível, como "a.b": valor.</summary>
    private static JsonObject Scalars(JsonNode node, int max)
    {
        var result = new JsonObject();
        void Visit(JsonNode? current, string prefix, int depth)
        {
            if (current is not JsonObject obj || depth > 1)
            {
                return;
            }

            foreach (var (key, child) in obj)
            {
                if (result.Count >= max)
                {
                    return;
                }

                var name = prefix.Length == 0 ? key : prefix + "." + key;
                if (child is JsonValue value)
                {
                    result[name] = value.DeepClone();
                }
                else if (child is JsonObject)
                {
                    Visit(child, name, depth + 1);
                }
            }
        }

        Visit(node, string.Empty, 0);
        return result;
    }

    /// <summary>Uma decisão do histórico em poucos campos (os simples, até 10; listas e objetos ficam de fora).</summary>
    private static JsonNode DecisionSummary(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is JsonObject obj)
            {
                var summary = new JsonObject();
                foreach (var (key, child) in obj)
                {
                    if (summary.Count >= 10)
                    {
                        break;
                    }

                    if (child is JsonValue value)
                    {
                        summary[key] = value.DeepClone();
                    }
                }

                return summary;
            }
        }
        catch (JsonException)
        {
        }

        return JsonValue.Create(line.Length <= 300 ? line : line[..300] + "…");
    }
}
