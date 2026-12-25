using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Ai;

namespace ModBridge.Scripting;

/// <summary>
/// Revisão dos reflexos depois de uma luta (nível 4, NIVEL-4-E-PLANOS §9.3): manda à IA as decisões da luta (situação,
/// ação, recompensas com as partes), os impactos e o bom senso atuais, e guarda até <see cref="LearningSuggestions.MaxPerFight"/>
/// sugestões <b>pendentes</b> em <c>.state/aprendizado/&lt;reflexo&gt;/sugestoes.json</c>. Nada é aplicado: quem aceita é o
/// Studio (<c>learning/suggestions/accept</c>). Sem IA (motor fechado ou o modelo carregando) não revisa.
/// </summary>
internal sealed class LearningSuggestionReviewer
{
    /// <summary>Decisões de cada reflexo que vão no pedido, no máximo (as mais recentes da luta).</summary>
    public const int MaxDecisions = 25;

    /// <summary>Teto do valor sugerido para um impacto.</summary>
    public const double MaxImpactValue = 100;

    internal const string SystemText =
        "Você revisa como os reflexos de combate de um personagem se saíram numa luta e, só se valer a pena, sugere "
        + "ajustes de pesos para uma pessoa aprovar (nada é aplicado sem ela). Dois tipos:\n"
        + "- \"impacto\": mudar o valor (recompensa) de um impacto da lista (campo \"id\"). Positivo = bom, negativo = ruim.\n"
        + "- \"bom_senso\": mudar o peso inicial de uma ação (\"acao\") numa característica=valor (\"caracteristica\", \"valor\"), "
        + "de -10 a 10; positivo = preferir a ação nessa situação, negativo = evitar.\n"
        + "Regras: no máximo 3 sugestões; só quando as decisões mostram um problema claro (uma ação que deu ruim várias "
        + "vezes na mesma situação, ou uma recompensa que não combina com o que aconteceu); use só reflexos, ids, "
        + "características, valores e ações das listas; \"atual\" é o valor de agora; \"motivo\" curto, em português, "
        + "citando o que aconteceu. Sem nada a sugerir: \"sugestoes\": [].";

    private readonly Func<AiEnvironment> _ai;
    private readonly string? _profile;
    private readonly IScriptLog _log;

    /// <param name="ai">O ambiente de IA atual (o do contexto do cérebro).</param>
    /// <param name="profile">Perfil de IA (nulo = o padrão do projeto).</param>
    /// <param name="log">Log.</param>
    public LearningSuggestionReviewer(Func<AiEnvironment> ai, string? profile, IScriptLog log)
    {
        _ai = ai;
        _profile = profile;
        _log = log;
    }

    /// <summary>
    /// Revisa as decisões tomadas desde <paramref name="since"/> pelos <paramref name="reflexes"/> e guarda as sugestões
    /// válidas (até 3). Devolve as guardadas (vazio sem decisões, sem IA ou sem nada a sugerir). Só lança o cancelamento.
    /// </summary>
    public async Task<IReadOnlyList<LearningSuggestionInfo>> ReviewAsync(
        LearningCenter center,
        IReadOnlyList<string> reflexes,
        DateTimeOffset since,
        CancellationToken ct)
    {
        if (center.Location is not { } root)
        {
            return [];
        }

        var fight = Collect(center, reflexes, since);
        if (fight.Count == 0)
        {
            return [];
        }

        var env = _ai();
        if (await ReflectionAi.NotReadyAsync(env, _profile, ct).ConfigureAwait(false) is { } why)
        {
            _log.Debug($"refletir: revisão dos reflexos pulada ({why}).");
            return [];
        }

        AiResult result;
        try
        {
            result = await env.For(_profile, "refletir:reflexos").Request()
                .AppendSystem(SystemText)
                .WithContext("Luta", Describe(fight))
                .Prompt("Revise a luta e responda com o JSON das sugestões (lista vazia se está tudo bem).")
                .Tag("refletir:reflexos")
                .SendJsonAsync(Schema(fight.Select(f => f.Name).ToList()), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is AiException or ArgumentException)
        {
            _log.Debug($"refletir: a revisão dos reflexos falhou ({ex.Message}).");
            return [];
        }

        var accepted = Validate(result.Text, fight, out var notes);
        foreach (var note in notes)
        {
            _log.Debug($"refletir: sugestão ignorada ({note}).");
        }

        var saved = new List<LearningSuggestionInfo>();
        foreach (var group in accepted.GroupBy(a => a.Reflex, StringComparer.Ordinal))
        {
            try
            {
                LearningSuggestions.Add(root, group.Key, group.Select(g => g.Data).ToList());
                saved.AddRange(group.Select(g => g.Data.ToInfo(g.Data.Current)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"refletir: não deu para guardar as sugestões do reflexo '{group.Key}' ({ex.Message}).");
            }
        }

        if (saved.Count > 0)
        {
            _log.Info($"refletir: {saved.Count} sugestão(ões) de peso para aprovar no Studio (Aprendizado → Sugestões).");
        }

        return saved;
    }

    // ------------------------------------------------------------------ entrada

    /// <summary>O que um reflexo fez na luta e o que ele tem hoje.</summary>
    internal sealed record FightReflex(
        string Name,
        IReadOnlyList<LearningDecisionInfo> Decisions,
        IReadOnlyList<LearningImpactInfo> Impacts,
        IReadOnlyList<LearningPriorInfo> Priors,
        IReadOnlyList<string> Actions,
        IReadOnlySet<string> Features);

    /// <summary>As decisões da luta de cada reflexo (só os que decidiram algo).</summary>
    internal static List<FightReflex> Collect(LearningCenter center, IReadOnlyList<string> reflexes, DateTimeOffset since)
    {
        var sinceMs = since.ToUnixTimeMilliseconds();
        var list = new List<FightReflex>();
        foreach (var name in reflexes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                // As ações da luta ("nada" não conta: a luta é o reflexo agindo).
                var decisions = center.Decisions(name, 300)
                    .Where(d => d.At >= sinceMs && d.Executed && !string.Equals(d.Action, ReflexDefinition.Idle, StringComparison.Ordinal))
                    .Take(MaxDecisions)
                    .Reverse()
                    .ToList();
                if (decisions.Count == 0)
                {
                    continue;
                }

                var priors = center.Priors(name).Priors;
                var weights = center.Weights(name);
                var features = new HashSet<string>(StringComparer.Ordinal);
                foreach (var d in decisions)
                {
                    foreach (var f in d.Features)
                    {
                        features.Add(LearningNames.Key(f.Name, f.Value));
                    }
                }

                foreach (var p in priors)
                {
                    features.Add(LearningNames.Key(p.Feature, p.Value));
                }

                foreach (var row in weights.Rows)
                {
                    features.Add(LearningNames.Key(row.Feature, row.Value));
                }

                list.Add(new FightReflex(name, decisions, center.Impacts(name), priors, weights.Actions, features));
            }
            catch (KeyNotFoundException)
            {
                // Reflexo que sumiu na recarga.
            }
        }

        return list;
    }

    /// <summary>O texto da luta (um bloco por reflexo).</summary>
    internal static string Describe(IReadOnlyList<FightReflex> fight)
    {
        var sb = new StringBuilder();
        foreach (var r in fight)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append("Reflexo \"").Append(r.Name).Append("\"\n");
            sb.Append("Ações: ").Append(string.Join(", ", r.Actions)).Append('\n');
            sb.Append("Impactos (id: valor atual — descrição):\n");
            foreach (var i in r.Impacts.Where(i => i.Enabled))
            {
                sb.Append("- ").Append(i.Id).Append(": ").Append(Format(i.Value))
                    .Append(i.PerAmount ? " por unidade" : i.Kind == "continuo" ? " por segundo" : string.Empty)
                    .Append(" — ").Append(string.IsNullOrWhiteSpace(i.Description) ? i.Label : i.Description).Append('\n');
            }

            sb.Append("Bom senso (característica=valor | ação: peso):\n");
            if (r.Priors.Count == 0)
            {
                sb.Append("- (nenhum)\n");
            }

            foreach (var p in r.Priors)
            {
                sb.Append("- ").Append(p.Feature).Append('=').Append(p.Value).Append(" | ").Append(p.Action).Append(": ")
                    .Append(Format(p.Weight)).Append('\n');
            }

            sb.Append("Decisões da luta (da mais velha para a mais nova):\n");
            foreach (var d in r.Decisions)
            {
                sb.Append("- ").Append(DateTimeOffset.FromUnixTimeMilliseconds(d.At).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))
                    .Append(' ').Append(d.Action)
                    .Append(d.Level switch { 0 => " (emergência)", 2 => " (tática do motor)", _ => string.Empty })
                    .Append(d.Explored ? " (explorando)" : string.Empty)
                    .Append(" | ").Append(string.Join("; ", d.Features.Select(f => f.Name + "=" + f.Value)))
                    .Append(" | total ").Append(Format(d.Total));
                if (d.Rewards.Count > 0)
                {
                    sb.Append(": ").Append(string.Join("; ", d.Rewards.Select(w =>
                        w.Impact + " " + Format(w.Value) + (string.IsNullOrWhiteSpace(w.Detail) ? string.Empty : " (" + w.Detail + ")"))));
                }

                if (!d.Closed)
                {
                    sb.Append(" (ainda aberta)");
                }

                sb.Append('\n');
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>O esquema da resposta: <c>{ "sugestoes": [ ... até 3 ] }</c>.</summary>
    internal static string Schema(IReadOnlyList<string> reflexes)
    {
        static JsonObject OrNull(string type) => new() { ["type"] = new JsonArray(type, "null") };
        var item = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["tipo"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(LearningSuggestionKinds.Impact, LearningSuggestionKinds.Prior) },
                ["reflexo"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(reflexes.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) },
                ["id"] = OrNull("string"),
                ["caracteristica"] = OrNull("string"),
                ["valor"] = OrNull("string"),
                ["acao"] = OrNull("string"),
                ["atual"] = OrNull("number"),
                ["sugerido"] = new JsonObject { ["type"] = "number" },
                ["motivo"] = new JsonObject { ["type"] = "string" },
            },
            ["required"] = new JsonArray("tipo", "reflexo", "id", "caracteristica", "valor", "acao", "atual", "sugerido", "motivo"),
            ["additionalProperties"] = false,
        };
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["sugestoes"] = new JsonObject { ["type"] = "array", ["maxItems"] = LearningSuggestions.MaxPerFight, ["items"] = item },
            },
            ["required"] = new JsonArray("sugestoes"),
            ["additionalProperties"] = false,
        };
        return schema.ToJsonString();
    }

    // ------------------------------------------------------------------ validação

    /// <summary>Uma sugestão válida (com o reflexo).</summary>
    internal sealed record Accepted(string Reflex, LearningSuggestionData Data);

    /// <summary>
    /// Lê a resposta (<c>{ "sugestoes": [...] }</c> ou a lista direto) e fica com as válidas: reflexo da luta, impacto que
    /// existe, característica=valor conhecida e ação do reflexo, número finito e diferente do atual; no máximo 3, sem
    /// repetir o alvo. O <c>atual</c> é sempre o de agora (não o da IA).
    /// </summary>
    internal static List<Accepted> Validate(string json, IReadOnlyList<FightReflex> fight, out List<string> notes)
    {
        notes = [];
        var accepted = new List<Accepted>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        }
        catch (JsonException ex)
        {
            notes.Add($"resposta não é JSON: {ex.Message}");
            return accepted;
        }

        using (document)
        {
            var root = document.RootElement;
            var items = root.ValueKind == JsonValueKind.Array
                ? root
                : ReflectionAi.Child(root, JsonValueKind.Array, "sugestoes", "sugestões", "suggestions");
            if (items is not { } array)
            {
                return accepted;
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var element in array.EnumerateArray())
            {
                if (accepted.Count >= LearningSuggestions.MaxPerFight)
                {
                    notes.Add($"passou de {LearningSuggestions.MaxPerFight} por luta");
                    break;
                }

                if (Check(element, fight, now, notes) is { } ok
                    && !accepted.Any(a => string.Equals(a.Reflex, ok.Reflex, StringComparison.Ordinal)
                                          && a.Data.Kind == ok.Data.Kind && a.Data.Target == ok.Data.Target))
                {
                    accepted.Add(ok);
                }
            }
        }

        return accepted;
    }

    private static Accepted? Check(JsonElement e, IReadOnlyList<FightReflex> fight, long now, List<string> notes)
    {
        var reflexName = ReflectionAi.Text(e, "reflexo", "reflex");
        var reflex = reflexName is null
            ? fight.Count == 1 ? fight[0] : null
            : fight.FirstOrDefault(f => string.Equals(f.Name, reflexName, StringComparison.OrdinalIgnoreCase));
        if (reflex is null)
        {
            notes.Add($"reflexo desconhecido: '{reflexName}'");
            return null;
        }

        var kind = (ReflectionAi.Text(e, "tipo", "kind") ?? string.Empty).Replace(' ', '_').ToLowerInvariant();
        var suggested = ReflectionAi.Number(e, "sugerido", "suggested");
        if (suggested is not { } value)
        {
            notes.Add("sem valor sugerido");
            return null;
        }

        var reason = ReflectionAi.Shorten(ReflectionAi.Text(e, "motivo", "reason") ?? "(sem motivo)", 300);
        if (kind == LearningSuggestionKinds.Impact)
        {
            var id = ReflectionAi.Text(e, "id", "impacto");
            var impact = reflex.Impacts.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            if (impact is null)
            {
                notes.Add($"impacto desconhecido: '{id}'");
                return null;
            }

            value = Math.Clamp(value, -MaxImpactValue, MaxImpactValue);
            if (Math.Abs(value - impact.Value) < 0.01)
            {
                notes.Add($"impacto '{impact.Id}' já vale {Format(value)}");
                return null;
            }

            return new Accepted(reflex.Name, new LearningSuggestionData
            {
                Id = LearningSuggestions.NewId(),
                At = now,
                Kind = LearningSuggestionKinds.Impact,
                Target = impact.Id,
                Impact = impact.Id,
                Current = impact.Value,
                Suggested = Math.Round(value, 3),
                Reason = reason,
            });
        }

        if (kind is LearningSuggestionKinds.Prior or "bomsenso" or "prior")
        {
            var feature = ReflectionAi.Text(e, "caracteristica", "característica", "feature");
            var featureValue = ReflectionAi.Text(e, "valor", "value");
            var actionName = ReflectionAi.Text(e, "acao", "ação", "action");
            if (feature is not null && featureValue is null && feature.Contains('=', StringComparison.Ordinal))
            {
                // "caracteristica": "ameaca_tipo=creeper"
                var index = feature.IndexOf('=', StringComparison.Ordinal);
                featureValue = feature[(index + 1)..].Trim();
                feature = feature[..index].Trim();
            }

            var action = reflex.Actions.FirstOrDefault(a => string.Equals(a, actionName, StringComparison.OrdinalIgnoreCase));
            var key = feature is null || featureValue is null ? null : LearningNames.Key(feature, featureValue);
            var known = key is null ? null : reflex.Features.FirstOrDefault(f => string.Equals(f, key, StringComparison.OrdinalIgnoreCase));
            if (action is null || known is null || known.IndexOf('|') >= 0 || known.IndexOf(LearningNames.CrossSeparator) >= 0)
            {
                notes.Add($"bom senso inválido: '{feature}={featureValue}' / '{actionName}'");
                return null;
            }

            var split = known.IndexOf('=', StringComparison.Ordinal);
            var cleanFeature = known[..split];
            var cleanValue = known[(split + 1)..];
            var target = LearningSuggestions.PriorTarget(cleanFeature, cleanValue, action);
            double? current = reflex.Priors.FirstOrDefault(p =>
                string.Equals(LearningSuggestions.PriorTarget(p.Feature, p.Value, p.Action), target, StringComparison.Ordinal))?.Weight;
            value = Math.Clamp(value, -LinearLearningModel.MaxWeight, LinearLearningModel.MaxWeight);
            if (current is { } now2 && Math.Abs(value - now2) < 0.01)
            {
                notes.Add($"bom senso '{target}' já vale {Format(value)}");
                return null;
            }

            return new Accepted(reflex.Name, new LearningSuggestionData
            {
                Id = LearningSuggestions.NewId(),
                At = now,
                Kind = LearningSuggestionKinds.Prior,
                Target = target,
                Feature = cleanFeature,
                Value = cleanValue,
                Action = action,
                Current = current,
                Suggested = Math.Round(value, 3),
                Reason = reason,
            });
        }

        notes.Add($"tipo desconhecido: '{kind}'");
        return null;
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
