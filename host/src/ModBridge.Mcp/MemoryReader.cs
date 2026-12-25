using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Memory;
using ModBridge.Scripting;

namespace ModBridge.Mcp;

/// <summary>
/// <c>ler_memoria</c>: lê (sem mudar nada) a memória dos personagens do projeto, a mesma do painel Memória do Studio
/// (<c>.state/memoria</c> ou <c>.state/memoria.db</c>; no projeto vinculado a um nativo, na pasta de dados).
/// </summary>
internal static class MemoryReader
{
    private const int MaxList = 60;
    private const int MaxFacts = 40;
    private const int MaxEpisodes = 15;
    private const int MaxRelationships = 20;

    public static async Task<JsonObject> ReadAsync(ScriptProject project, string? character, string? world, CancellationToken ct)
    {
        MemoryOptions options;
        try
        {
            options = project.CreateMemoryOptions();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            return new JsonObject { ["erro"] = "A seção \"memory\" do manifesto é inválida: " + ex.Message };
        }

        var location = Location(project, options);
        if (!HasData(options))
        {
            return new JsonObject
            {
                ["local"] = location,
                ["formato"] = options.Storage.ToString().ToLowerInvariant(),
                ["memorias"] = new JsonArray(),
                ["mensagem"] = "Nenhuma memória gravada ainda: ela aparece quando o projeto roda e usa ctx.Memory(\"nome\") (veja buscar_documentacao(\"memória\")).",
            };
        }

        await using var store = new MemoryStore(options);
        var all = await store.ListAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(character))
        {
            var list = new JsonArray();
            foreach (var info in all.Take(MaxList))
            {
                list.Add(new JsonObject
                {
                    ["nome"] = info.Name,
                    ["mundo"] = info.IsGlobal ? "(global)" : info.World,
                    ["fatos"] = info.Facts,
                    ["episodios"] = info.Episodes,
                    ["relacoes"] = info.Relationships,
                    ["temResumo"] = info.HasSummary,
                    ["atualizada"] = Format(info.UpdatedAt),
                });
            }

            var result = new JsonObject
            {
                ["local"] = location,
                ["formato"] = options.Storage.ToString().ToLowerInvariant(),
                ["total"] = all.Count,
                ["memorias"] = list,
                ["dica"] = "Para ver uma: ler_memoria(personagem = \"nome\").",
            };
            return result;
        }

        var matches = all
            .Where(i => string.Equals(i.Name, character.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(i => string.IsNullOrWhiteSpace(world)
                        || string.Equals(i.World, world.Trim(), StringComparison.OrdinalIgnoreCase)
                        || (i.IsGlobal && string.Equals(world.Trim(), "global", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(i => i.IsGlobal)
            .ThenByDescending(i => i.UpdatedAt ?? DateTimeOffset.MinValue)
            .ToList();
        if (matches.Count == 0)
        {
            var names = all.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxList).ToList();
            return new JsonObject
            {
                ["local"] = location,
                ["encontrada"] = false,
                ["mensagem"] = $"Nenhuma memória de '{character}'{(string.IsNullOrWhiteSpace(world) ? string.Empty : $" no mundo '{world}'")}.",
                ["personagens"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
            };
        }

        var chosen = matches[0];
        var snapshot = await store.GetSnapshotAsync(chosen.World, chosen.Name, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return new JsonObject { ["local"] = location, ["encontrada"] = false, ["mensagem"] = $"A memória de '{chosen.Name}' está vazia." };
        }

        var json = Snapshot(snapshot);
        json["local"] = location;
        if (matches.Count > 1)
        {
            json["outrosMundos"] = new JsonArray(matches.Skip(1).Select(m => (JsonNode?)JsonValue.Create(m.IsGlobal ? "(global)" : m.World)).ToArray());
        }

        return json;
    }

    private static JsonObject Snapshot(MemorySnapshot snapshot)
    {
        var facts = new JsonObject();
        foreach (var (key, value) in snapshot.Facts.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Take(MaxFacts))
        {
            facts[key] = ToNode(value);
        }

        var episodes = new JsonArray();
        foreach (var episode in snapshot.Episodes.TakeLast(MaxEpisodes))
        {
            var e = new JsonObject
            {
                ["quando"] = Format(episode.Time),
                ["texto"] = episode.Text,
            };
            if (!string.IsNullOrEmpty(episode.Kind))
            {
                e["tipo"] = episode.Kind;
            }

            if (episode.About.Count > 0)
            {
                e["sobre"] = string.Join(", ", episode.About);
            }

            if (Math.Abs(episode.Importance - 0.5) > 0.001)
            {
                e["importancia"] = Math.Round(episode.Importance, 2);
            }

            episodes.Add(e);
        }

        var relationships = new JsonArray();
        foreach (var r in snapshot.Relationships.OrderByDescending(x => Math.Abs(x.Affinity)).Take(MaxRelationships))
        {
            var rel = new JsonObject
            {
                ["quem"] = r.Who,
                ["afinidade"] = Math.Round(r.Affinity, 2),
                ["encontros"] = r.Meetings,
            };
            if (r.Notes.Count > 0)
            {
                rel["notas"] = string.Join(" | ", r.Notes.TakeLast(2));
            }

            relationships.Add(rel);
        }

        var json = new JsonObject
        {
            ["encontrada"] = true,
            ["nome"] = snapshot.Name,
            ["mundo"] = snapshot.IsGlobal ? "(global)" : snapshot.World,
            ["atualizada"] = Format(snapshot.UpdatedAt),
        };
        if (!string.IsNullOrWhiteSpace(snapshot.Summary))
        {
            json["resumo"] = snapshot.Summary;
        }

        json["fatos"] = facts;
        json["episodios"] = episodes;
        json["totalEpisodios"] = snapshot.Episodes.Count;
        json["relacoes"] = relationships;
        return json;
    }

    private static JsonNode? ToNode(JsonElement value)
    {
        try
        {
            return JsonNode.Parse(value.GetRawText());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool HasData(MemoryOptions options)
    {
        try
        {
            return options.Storage == MemoryStorage.Sqlite ? File.Exists(options.DatabasePath) : Directory.Exists(options.Directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string Location(ScriptProject project, MemoryOptions options)
    {
        var path = options.Storage == MemoryStorage.Sqlite ? options.DatabasePath : options.Directory;
        try
        {
            var relative = Path.GetRelativePath(project.Directory, Path.GetFullPath(path));
            return (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative).Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string? Format(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
