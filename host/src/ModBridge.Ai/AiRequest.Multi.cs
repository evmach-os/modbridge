using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Llm;

namespace ModBridge.Ai;

public sealed partial class AiRequest
{
    /// <summary>
    /// Votação: o mesmo conteúdo (print e contexto montados <b>uma vez</b>) vai a todos os
    /// <paramref name="profiles"/> em paralelo, cada um decidindo <typeparamref name="T"/>. Vence a maioria (pela
    /// serialização JSON do valor); empate = a ordem da lista. Perfil que falha conta como voto com erro (sem reserva
    /// dentro da votação). Todos falharam → lança.
    /// </summary>
    /// <exception cref="AiException">Nenhum perfil votou (ou lista vazia / perfil desconhecido no preparo).</exception>
    public Task<AiVote<T>> VoteAsync<T>(IReadOnlyList<string> profiles, CancellationToken ct = default) => VoteCoreAsync<T>(profiles, null, ct);

    /// <summary>Como <see cref="VoteAsync{T}"/>, com um JSON Schema pronto (scripts em Lua e TypeScript).</summary>
    public Task<AiVote<JsonElement>> VoteJsonAsync(string jsonSchema, IReadOnlyList<string> profiles, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonSchema);
        return VoteCoreAsync<JsonElement>(profiles, jsonSchema, ct);
    }

    private async Task<AiVote<T>> VoteCoreAsync<T>(IReadOnlyList<string> profiles, string? schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var started = Stopwatch.GetTimestamp();
        var names = profiles.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            var empty = new AiException("A votação precisa de pelo menos um perfil.", "error", _profile);
            Record("vote", _profile ?? Env.Settings.DefaultProfile, "", "", null, empty.Outcome, null, null, [], null, empty.Message, started);
            empty.MarkTraced();
            throw empty;
        }

        // conteúdo montado uma vez (o 1º perfil conhecido dá o teto do contexto)
        var settings = Env.Settings;
        var basis = names.FirstOrDefault(n => n == AiSettings.DefaultProfileName || settings.Profiles.ContainsKey(n)) ?? names[0];
        var (_, prepared) = await StartAsync(basis, "vote", started, acquire: false, ct).ConfigureAwait(false);
        var votes = await Task.WhenAll(names.Select(name => BallotAsync<T>(name, prepared, schema, ct))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var ballots = votes.Select(v => v.Ballot).ToArray();

        var groups = new List<(string Key, List<AiBallot<T>> Members, int First)>();
        for (var i = 0; i < ballots.Length; i++)
        {
            var ballot = ballots[i];
            if (!ballot.Ok)
            {
                continue;
            }

            var key = AiJson.Serialize(ballot.Value, typeof(T));
            var group = groups.FindIndex(g => g.Key == key);
            if (group >= 0)
            {
                groups[group].Members.Add(ballot);
            }
            else
            {
                groups.Add((key, new List<AiBallot<T>> { ballot }, i));
            }
        }

        if (groups.Count == 0)
        {
            var message = "Todos os perfis da votação falharam: " + string.Join("; ", ballots.Select(b => $"{b.Profile}: {b.Error}"));
            AiException failure = votes.All(v => v.Unavailable)
                ? new AiUnavailableException(message, names[0])
                : new AiException(message, "error", names[0]);
            failure.MarkTraced();
            throw failure;
        }

        var winner = groups.OrderByDescending(g => g.Members.Count).ThenBy(g => g.First).First();
        return new AiVote<T>(winner.Members[0].Value!, ballots, (double)winner.Members.Count / ballots.Length);
    }

    /// <summary>
    /// Roteador: o perfil <paramref name="classifierProfile"/> recebe só o prompt e escolhe um rótulo de
    /// <paramref name="routes"/> (rótulo → perfil; JSON com enum dos rótulos); o pedido inteiro vai ao perfil da rota.
    /// <see cref="AiResult.RouteLabel"/> diz qual. Classificador com erro → a 1ª rota (aviso no log).
    /// </summary>
    /// <exception cref="AiException">Sem rotas, sem prompt, motor fechado ou erro no perfil da rota.</exception>
    public async Task<AiResult> RouteAsync(string classifierProfile, IReadOnlyDictionary<string, string> routes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var started = Stopwatch.GetTimestamp();
        var labels = routes.Keys.Where(k => !string.IsNullOrWhiteSpace(k)).ToList();
        var prompt = PromptText;
        AiProfile classifier;
        try
        {
            if (labels.Count == 0)
            {
                throw new AiException("RouteAsync precisa de pelo menos uma rota (rótulo → perfil).", "error", classifierProfile);
            }

            if (prompt.Length == 0)
            {
                throw new AiException("RouteAsync precisa de um prompt para escolher a rota.", "error", classifierProfile);
            }

            classifier = Env.Settings.Resolve(classifierProfile);
            if (!Env.TryAcquireCall(classifier))
            {
                throw new AiRateLimitedException(
                    $"O perfil \"{classifier.Name}\" passou do limite de {classifier.MaxCallsPerMinute} chamadas por minuto.",
                    classifier.Name);
            }
        }
        catch (AiException e) when (!e.Traced)
        {
            Record("route", classifierProfile ?? "", "", "", null, e.Outcome, null, null, [], null, e.Message, started);
            e.MarkTraced();
            throw;
        }

        var system = string.Join(
            "\n\n",
            new[]
            {
                classifier.SystemPrompt?.Trim() ?? "",
                $"Você escolhe a rota de um pedido. Rotas possíveis: {string.Join(", ", labels)}. Responda só com o JSON {{\"rota\": \"<rota>\"}}.",
            }.Where(s => s.Length > 0));
        var question = new Prepared("", "", prompt, prompt, [], [], null);
        string label;
        try
        {
            var spec = new CallSpec
            {
                Mode = CallMode.Json,
                Primary = classifier,
                Kind = "route",
                Started = started,
                UseConversation = false,
                UseTools = false,
                SystemOverride = system,
                ParamsOverride = new LlmParams { MaxTokens = 64, Temperature = 0, Think = false },
                Schema = RouteSchema(labels),
            };
            var (_, choice) = await RunAsync<RouteChoice>(question, spec, ct).ConfigureAwait(false);
            label = labels.FirstOrDefault(l => string.Equals(l, choice?.Rota?.Trim(), StringComparison.Ordinal))
                    ?? labels.FirstOrDefault(l => string.Equals(l, choice?.Rota?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? labels[0];
        }
        catch (AiException e) when (e is not AiUnavailableException)
        {
            label = labels[0];
            Env.WarnThrottled(Source, "rota", $"IA: o roteador \"{classifier.Name}\" falhou ({e.Message}); usando a rota \"{label}\".");
        }

        var (result, _) = await ExecuteAsync<string>(CallMode.Text, routes[label], label, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Um voto (o erro vira voto com erro; <c>Unavailable</c> = o motor estava fechado).</summary>
    private async Task<(AiBallot<T> Ballot, bool Unavailable)> BallotAsync<T>(string name, Prepared prepared, string? schema, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            AiProfile profile;
            try
            {
                profile = Env.Settings.Resolve(name);
                if (!Env.TryAcquireCall(profile))
                {
                    throw new AiRateLimitedException(
                        $"O perfil \"{profile.Name}\" passou do limite de {profile.MaxCallsPerMinute} chamadas por minuto.",
                        profile.Name);
                }
            }
            catch (AiException e) when (!e.Traced)
            {
                Record("vote", name, "", "", prepared, e.Outcome, null, null, [], null, e.Message, started);
                e.MarkTraced();
                throw;
            }

            var spec = new CallSpec
            {
                Mode = CallMode.Json,
                Primary = profile,
                Kind = "vote",
                Started = started,
                Schema = schema,
                AllowFallback = false,
                UseConversation = false,
                UseTools = false,
            };
            var (_, value) = await RunAsync<T>(prepared, spec, ct).ConfigureAwait(false);
            return (new AiBallot<T>(name, value, true, null, Stopwatch.GetElapsedTime(started)), false);
        }
        catch (AiException e)
        {
            return (new AiBallot<T>(name, default, false, e.Message, Stopwatch.GetElapsedTime(started)), e is AiUnavailableException);
        }
    }

    /// <summary>Esquema <c>{"rota": "&lt;um dos rótulos&gt;"}</c>.</summary>
    private static string RouteSchema(IReadOnlyList<string> labels)
    {
        var options = new JsonArray(labels.Select(l => (JsonNode)JsonValue.Create(l)!).ToArray());
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["rota"] = new JsonObject { ["type"] = "string", ["enum"] = options },
            },
            ["required"] = new JsonArray(JsonValue.Create("rota")),
            ["additionalProperties"] = false,
        };
        return schema.ToJsonString();
    }

    /// <summary>Resposta do classificador.</summary>
    internal sealed record RouteChoice(string Rota);
}
