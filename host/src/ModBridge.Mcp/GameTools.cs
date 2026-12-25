using System.Reflection;
using System.Text.Json.Nodes;
using ModBridge.Mcp.Rpc;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Mcp;

/// <summary><c>estado_do_jogo</c>, <c>enviar_chat</c>, <c>listar_eventos</c> e <c>listar_capacidades</c>.</summary>
internal static class GameTools
{
    // ------------------------------------------------------------------ estado_do_jogo

    public static async Task<JsonObject> GameStateAsync(McpProjectContext context, ProjectRunner runner, int radius, CancellationToken ct)
    {
        await using var lease = await GameAccess.AcquireAsync(context, runner, game: null, required: true, ct).ConfigureAwait(false);
        var session = lease!.Session;
        var caps = session.Capabilities;
        var result = new JsonObject
        {
            ["sessao"] = GameAccess.SessionJson(session),
            ["origem"] = lease.Origin,
        };

        Vec3? here = null;
        EntityState? local = null;
        if (caps.Has(CapabilityNames.PlayerQuery))
        {
            try
            {
                var players = await session.Player.GetPlayersAsync(ct).ConfigureAwait(false);
                local = players.FirstOrDefault(p => p.Tags.Contains(EntityTags.Local)) ?? players.FirstOrDefault();
                if (local is null)
                {
                    result["jogador"] = new JsonObject { ["erro"] = "A sessão não tem jogador agora (no Minecraft: entre num mundo)." };
                }
                else
                {
                    here = local.Position;
                    result["jogador"] = Entity(local, null, includeWorld: true);
                }

                var others = new JsonArray();
                foreach (var other in players.Where(x => !ReferenceEquals(x, local)).Take(10))
                {
                    others.Add(Entity(other, here, includeWorld: false));
                }

                if (others.Count > 0)
                {
                    result["outrosJogadores"] = others;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result["jogador"] = Failure(ex);
            }
        }
        else
        {
            result["jogador"] = Missing(CapabilityNames.PlayerQuery);
        }

        if (local is not null && result["jogador"] is JsonObject player && caps.Has(CapabilityNames.PlayerInventory))
        {
            try
            {
                var inventory = await session.Player.GetInventoryAsync(null, ct).ConfigureAwait(false);
                var hands = new JsonObject
                {
                    ["principal"] = Item(inventory.MainHand),
                    ["secundaria"] = Item(inventory.OffHand),
                };
                player["mao"] = hands;
                if (inventory.MaxFood > 0)
                {
                    player["fome"] = $"{Round(inventory.Food)}/{Round(inventory.MaxFood)}";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                player["mao"] = Failure(ex);
            }
        }

        if (caps.Has(CapabilityNames.NpcQuery))
        {
            try
            {
                var npcs = await session.Npcs.ListAsync(near: here, radius: here is null ? 0 : radius, limit: 40, ct: ct).ConfigureAwait(false);
                var list = new JsonArray();
                foreach (var npc in npcs
                             .OrderBy(n => here is null || n.Position is null ? 0 : Distance(here, n.Position))
                             .Take(15))
                {
                    list.Add(Entity(npc, here, includeWorld: false));
                }

                result["entidadesPerto"] = list;
                if (here is not null)
                {
                    result["raio"] = radius;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result["entidadesPerto"] = Failure(ex);
            }
        }
        else
        {
            result["entidadesPerto"] = Missing(CapabilityNames.NpcQuery);
        }

        if (caps.Has(CapabilityNames.CompanionSpawn))
        {
            try
            {
                var companions = await session.Companions.ListAsync(ct).ConfigureAwait(false);
                var list = new JsonArray();
                foreach (var companion in companions.Take(10))
                {
                    var json = Entity(companion, here, includeWorld: false);
                    if (companion.Extra.TryGetValue("owner", out var owner) && owner.KindCase == Value.KindOneofCase.StringValue
                        && owner.StringValue.Length > 0)
                    {
                        json["dono"] = owner.StringValue;
                    }

                    if (companion.Target is { Id.Length: > 0 } target)
                    {
                        json["alvo"] = target.Id;
                    }

                    list.Add(json);
                }

                result["parceiros"] = list;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result["parceiros"] = Failure(ex);
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ enviar_chat

    public static async Task<JsonObject> SendChatAsync(McpProjectContext context, ProjectRunner runner, string text, int waitSeconds, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            throw new McpToolException("O texto está vazio.");
        }

        if (text.Length > 256)
        {
            throw new McpToolException("Texto longo demais para o chat (máximo 256 caracteres).");
        }

        if (text.StartsWith('/'))
        {
            throw new McpToolException(
                "Comandos do jogo (começando com /) não são enviados pelo MCP: eles mudam o mundo de verdade. " +
                "Mande mensagens comuns ou comandos do projeto (ex.: !seguir); comandos do jogo, só o jogador.");
        }

        await using var lease = await GameAccess.AcquireAsync(context, runner, game: null, required: true, ct).ConfigureAwait(false);
        var session = lease!.Session;
        if (!session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            throw new McpToolException(
                $"O jogo da sessão {session.Id} ({session.Game}) não tem a capacidade {CapabilityNames.PlayerChat}: não dá para mandar chat como o jogador.");
        }

        var running = runner.Active is not null || ProjectRunMarker.TryRead(context.ProjectDirectory) is not null;
        var offset = ProjectRunMarker.LogLength(context.ProjectDirectory);
        CommandReply reply;
        try
        {
            reply = await session.Player.ChatAsync(text, null, ct).ConfigureAwait(false);
        }
        catch (ModBridgeException ex)
        {
            throw new McpToolException("O jogo recusou a mensagem: " + ex.Message);
        }

        if (waitSeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct).ConfigureAwait(false);
        }

        var after = new JsonArray();
        foreach (var line in ProjectRunMarker.ReadLogSince(context.ProjectDirectory, offset, 40))
        {
            after.Add(line);
        }

        var result = new JsonObject
        {
            ["enviado"] = true,
            ["sessao"] = GameAccess.SessionJson(session),
            ["origem"] = lease.Origin,
            ["texto"] = text,
            ["resposta"] = reply.Code.ToString(),
            ["projetoRodando"] = running,
            ["logDepois"] = after,
        };
        if (!running)
        {
            result["aviso"] = "O projeto não está rodando: nenhum script dele vai reagir. Rode com rodar_projeto(manter_rodando=true) e mande de novo.";
        }
        else if (after.Count == 0)
        {
            result["dica"] = "Nada novo no log nesse tempo: aumente esperar_segundos ou confira com ler_logs.";
        }

        return result;
    }

    // ------------------------------------------------------------------ listar_eventos

    public static async Task<JsonObject> ListEventsAsync(McpProjectContext context, ProjectRunner runner, string? game, string? filter, CancellationToken ct)
    {
        await using var lease = await GameAccess.AcquireAsync(context, runner, game, required: false, ct).ConfigureAwait(false);
        HashSet<string>? available = null;
        if (lease is not null)
        {
            available = EventCatalog.ForCapabilities(lease.Session.Capabilities.Names)
                .Select(e => e.Type)
                .ToHashSet(StringComparer.Ordinal);
        }

        var normalizedFilter = string.IsNullOrWhiteSpace(filter) ? null : DocumentationSearch.Normalize(filter.Trim());
        var list = new JsonArray();
        foreach (var info in EventCatalog.All)
        {
            if (normalizedFilter is not null
                && !DocumentationSearch.Normalize(info.Type).Contains(normalizedFilter, StringComparison.Ordinal)
                && !DocumentationSearch.Normalize(info.Description).Contains(normalizedFilter, StringComparison.Ordinal))
            {
                continue;
            }

            var json = new JsonObject
            {
                ["tipo"] = info.Type,
                ["descricao"] = info.Description,
            };
            if (info.Capability is not null)
            {
                json["capacidade"] = info.Capability;
            }

            if (info.Source.Length > 0)
            {
                json["source"] = info.Source;
            }

            if (info.Target.Length > 0)
            {
                json["target"] = info.Target;
            }

            if (info.DataKeys.Count > 0)
            {
                json["dados"] = new JsonArray(info.DataKeys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray());
            }

            if (info.Payload is not null)
            {
                json["payload"] = info.Payload;
            }

            if (available is not null)
            {
                json["disponivel"] = available.Contains(info.Type);
            }

            list.Add(json);
        }

        var result = new JsonObject
        {
            ["fonte"] = lease is null ? "catálogo" : "catálogo + capacidades da sessão conectada",
        };
        if (lease is not null)
        {
            result["sessao"] = GameAccess.SessionJson(lease.Session);
        }
        else
        {
            result["aviso"] = game is null
                ? "Sem jogo conectado: é o catálogo inteiro. Cada evento só chega se o jogo tiver a capacidade indicada."
                : $"Nenhuma sessão do jogo '{game}' conectada: é o catálogo inteiro. Cada evento só chega se o jogo tiver a capacidade indicada.";
        }

        result["total"] = list.Count;
        result["eventos"] = list;
        result["uso"] = "Num projeto: classe [OnEvent(\"tipo\")] : IEventHandler em Eventos/<tipo>/ (curinga: \"entity.*\" na pasta Eventos/entity.todos/).";
        return result;
    }

    // ------------------------------------------------------------------ listar_capacidades

    public static async Task<JsonObject> ListCapabilitiesAsync(McpProjectContext context, ProjectRunner runner, string? game, CancellationToken ct)
    {
        var catalog = typeof(CapabilityNames)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => f.GetRawConstantValue() as string)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        await using var lease = await GameAccess.AcquireAsync(context, runner, game, required: false, ct).ConfigureAwait(false);
        var result = new JsonObject();
        if (lease is not null)
        {
            var caps = new JsonArray();
            foreach (var capability in lease.Session.Capabilities.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                caps.Add(capability.Version > 1 ? $"{capability.Name} (v{capability.Version})" : capability.Name);
            }

            result["sessao"] = GameAccess.SessionJson(lease.Session);
            result["origem"] = lease.Origin;
            result["capacidades"] = caps;
            var missing = catalog.Where(n => !lease.Session.Capabilities.Has(n)).ToList();
            result["semEstas"] = new JsonArray(missing.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        }
        else
        {
            result["aviso"] = game is null
                ? "Sem jogo conectado: é a lista de todas as capacidades conhecidas. Cada jogo declara só as que tem."
                : $"Nenhuma sessão do jogo '{game}' conectada: é a lista de todas as capacidades conhecidas.";
            result["catalogo"] = new JsonArray(catalog.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        }

        result["uso"] = "No código: ctx.Session.Capabilities.Has(\"nome\") antes de usar algo que nem todo jogo tem.";
        return result;
    }

    // ------------------------------------------------------------------ formatação

    private static JsonObject Entity(EntityState e, Vec3? from, bool includeWorld)
    {
        var json = new JsonObject
        {
            ["nome"] = string.IsNullOrEmpty(e.Name) ? e.Type : e.Name,
        };
        if (!string.IsNullOrEmpty(e.Type))
        {
            json["tipo"] = e.Type;
        }

        if (e.Ref is { Id.Length: > 0 } reference)
        {
            json["id"] = reference.Id;
        }

        if (e.Position is { } p)
        {
            json["posicao"] = new JsonArray(Round(p.X), Round(p.Y), Round(p.Z));
            if (from is not null)
            {
                json["distancia"] = Round(Distance(from, p));
            }
        }

        if (e.MaxHealth > 0 || e.Health > 0)
        {
            json["vida"] = e.MaxHealth > 0 ? $"{Round(e.Health)}/{Round(e.MaxHealth)}" : Round(e.Health).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!e.Alive)
        {
            json["vivo"] = false;
        }

        if (!string.IsNullOrEmpty(e.Pose) && !string.Equals(e.Pose, "standing", StringComparison.Ordinal))
        {
            json["pose"] = e.Pose;
        }

        if (e.Tags.Count > 0)
        {
            json["marcadores"] = new JsonArray(e.Tags.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        }

        if (includeWorld && !string.IsNullOrEmpty(e.World))
        {
            json["mundo"] = e.World;
        }

        return json;
    }

    private static string? Item(InventoryItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.Id))
        {
            return null;
        }

        var name = string.IsNullOrEmpty(item.Name) ? item.Id : $"{item.Name} ({item.Id})";
        return item.Count > 1 ? $"{name} x{item.Count}" : name;
    }

    private static JsonObject Missing(string capability) => new()
    {
        ["indisponivel"] = $"o jogo não tem a capacidade {capability}",
    };

    private static JsonObject Failure(Exception ex) => new()
    {
        ["erro"] = ex.Message,
    };

    private static double Round(double value) => Math.Round(value, 1);

    private static double Distance(Vec3 a, Vec3 b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }
}
