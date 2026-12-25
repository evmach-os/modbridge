using System.Diagnostics;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Llm;

namespace ModBridge.Authoring.Agents;

/// <summary>Qual modelo do motor-llm o agente usa.</summary>
/// <param name="Profile">O perfil de IA (modelo, system e temperatura); o system dele entra depois do system do agente.</param>
/// <param name="Model">Troca o modelo do perfil (vazio = o do perfil; vazio nos dois = o padrão).</param>
/// <param name="Address">Endereço do motor (nulo = o padrão).</param>
public sealed record AgentModelChoice(AiProfile Profile, string? Model = null, string? Address = null);

/// <summary>Um passo do agente, para o painel.</summary>
/// <param name="Kind"><c>status</c>, <c>user</c>, <c>text</c>, <c>tool</c>, <c>compile</c>, <c>error</c> ou <c>done</c>.</param>
/// <param name="Text">A frase.</param>
/// <param name="Detail">Detalhe (argumentos e resultado da ferramenta, erros da compilação).</param>
/// <param name="Ok">Deu certo?</param>
/// <param name="ElapsedMs">Duração, quando se aplica.</param>
public sealed record AgentStep(string Kind, string Text, string? Detail = null, bool Ok = true, long? ElapsedMs = null);

/// <summary>
/// Uma conversa com o motor-llm em que o modelo trabalha com ferramentas. Cliente próprio (mais rodadas de ferramenta que o dos
/// scripts) e prioridade baixa: um pedido do jogo passa na frente. O portão dos modelos online fica aqui: com modelo online e sem
/// o aceite registrado no motor, <see cref="OpenAsync"/> lança <see cref="OnlineConsentException"/> antes de mandar qualquer coisa.
/// </summary>
public sealed class MotorConversation : IAsyncDisposable
{
    /// <summary>Rodadas de ferramenta por pedido.</summary>
    public const int MaxToolRounds = 60;

    private const int MaxToolResult = 14_000;

    private readonly MotorLlmClient _client;
    private readonly bool _ownsClient;
    private readonly LlmSession _session;
    private readonly LlmParams _parameters;

    private MotorConversation(MotorLlmClient client, bool ownsClient, LlmSession session, LlmParams parameters, string model, bool online, bool image)
    {
        _client = client;
        _ownsClient = ownsClient;
        _session = session;
        _parameters = parameters;
        Model = model;
        IsOnline = online;
        AcceptsImage = image;
    }

    /// <summary>O modelo que responde.</summary>
    public string Model { get; }

    /// <summary>Roda numa API externa (os dados saem do computador, com o aceite).</summary>
    public bool IsOnline { get; }

    /// <summary>Aceita imagem.</summary>
    public bool AcceptsImage { get; }

    /// <summary>Resolve o modelo, confere o aceite (se online) e abre a sessão.</summary>
    /// <exception cref="OnlineConsentException">Modelo online sem o aceite.</exception>
    /// <exception cref="AuthoringException">Motor fechado, modelo inexistente ou sem ferramentas.</exception>
    public static async Task<MotorConversation> OpenAsync(AgentModelChoice choice, string name, string system, CancellationToken ct)
    {
        LlmAddress? address = null;
        var text = string.IsNullOrWhiteSpace(choice.Address) ? AiMotors.DefaultAddress : choice.Address;
        if (!string.IsNullOrWhiteSpace(text) && !LlmAddress.TryParse(text, out address))
        {
            throw new AuthoringException($"Endereço do motor-llm inválido: \"{text}\".");
        }

        address ??= LlmAddress.FromEnvironment();
        var client = MotorLlmClient.Create(address, new LlmOptions { ClientName = "modbridge-studio", MaxToolRounds = MaxToolRounds });
        try
        {
            var (model, info) = await ResolveModelAsync(client, choice, ct).ConfigureAwait(false);
            if (info is { Tools: false })
            {
                throw new AuthoringException($"O modelo {model} não usa ferramentas: escolha outro (ex.: gemma-4-E4B-it, Qwen3.5 ou um modelo online).");
            }

            var profile = choice.Profile;
            var parameters = new LlmParams
            {
                // O teto do perfil é pensado para falas curtas no jogo; aqui o modelo escreve arquivos.
                MaxTokens = Math.Max(profile.MaxTokens ?? 0, 6000),
                Temperature = profile.Temperature ?? 0.2f,
                Think = profile.Think,
                Priority = -1,
            };
            var fullSystem = string.IsNullOrWhiteSpace(profile.SystemPrompt) ? system : system + "\n\n" + profile.SystemPrompt;
            var session = client.Session($"{name}-{Guid.NewGuid():N}", fullSystem, parameters, model);
            return new MotorConversation(client, true, session, parameters, model, AiMotors.IsOnlineModel(model) || info?.IsOnline == true, info?.Image ?? false);
        }
        catch (Exception ex) when (ex is not (AuthoringException or OperationCanceledException))
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw Describe(ex);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// O modelo que vai responder e, se for online, a conferência do aceite. A lista do motor só traz os online com o aceite; por
    /// isso um nome <c>provedor:modelo</c> é conferido mesmo sem aparecer nela, e o padrão do motor é conferido se for online.
    /// </summary>
    private static async Task<(string Model, LlmModel? Info)> ResolveModelAsync(MotorLlmClient client, AgentModelChoice choice, CancellationToken ct)
    {
        var wanted = new[] { choice.Model, choice.Profile.Model, AiMotors.DefaultModel }.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))?.Trim();
        var models = await client.ListModelsAsync(ct).ConfigureAwait(false);
        var info = wanted is null
            ? models.FirstOrDefault(m => m.IsDefault)
            : models.FirstOrDefault(m => string.Equals(m.Name, wanted, StringComparison.OrdinalIgnoreCase));
        var model = info?.Name ?? wanted
            ?? throw new AuthoringException("O motor-llm não tem um modelo padrão: escolha um em \"IA e modelos\".");
        if (AiMotors.IsOnlineModel(model) || info?.IsOnline == true)
        {
            var status = await client.GetOnlineStatusAsync(ct).ConfigureAwait(false);
            if (!status.Consent.Accepted)
            {
                throw new OnlineConsentException(
                    $"O modelo {model} é online: o seu pedido e os arquivos que a IA ler iriam para o provedor. Aceite em "
                    + "\"IA e modelos\" › Modelos online, ou escolha um modelo local. Nada foi enviado.");
            }
        }
        else if (info is null)
        {
            throw new AuthoringException($"O motor-llm não tem o modelo {model}. Baixe-o na tela Modelos do motor ou escolha outro.");
        }

        return (model, info);
    }

    /// <summary>Manda a mensagem e executa as ferramentas que o modelo pedir, até a resposta final.</summary>
    public async Task<LlmReply> AskAsync(string text, LlmToolbox tools, IReadOnlyList<LlmImage>? images, CancellationToken ct)
    {
        try
        {
            return await _session.AskWithToolsAsync(text, tools, _parameters, images is { Count: > 0 } && AcceptsImage ? images : null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (AuthoringException or OperationCanceledException))
        {
            throw Describe(ex);
        }
    }

    /// <summary>
    /// Uma ferramenta: registra o passo, transforma erro esperado em texto para o modelo corrigir e corta resultado grande demais.
    /// </summary>
    public static void AddTool(LlmToolbox box, Action<AgentStep> report, string name, string description, string schema,
        Func<JsonElement, string> title, Func<JsonElement, CancellationToken, Task<string>> run) =>
        box.Add(name, description, schema, async (json, ct) =>
        {
            var watch = Stopwatch.StartNew();
            var label = name;
            try
            {
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AuthoringException("Os argumentos precisam ser um objeto JSON.");
                }

                label = title(document.RootElement);
                var result = await run(document.RootElement, ct).ConfigureAwait(false);
                report(new AgentStep("tool", label, Trim(result, 4000), true, watch.ElapsedMilliseconds));
                return Trim(result, MaxToolResult);
            }
            catch (Exception ex) when (ex is AuthoringException and not OnlineConsentException or JsonException)
            {
                report(new AgentStep("tool", label, ex.Message, false, watch.ElapsedMilliseconds));
                return "erro: " + ex.Message;
            }
        });

    /// <summary>Texto de um argumento (vazio se não veio).</summary>
    public static string Arg(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ValueKind == JsonValueKind.Null ? string.Empty : value.GetRawText()
            : string.Empty;

    /// <summary>Número de um argumento (nulo se não veio ou não é número).</summary>
    public static double? Number(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.Number ? value.GetDouble()
                : value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null
            : null;

    /// <summary>Corta o texto em <paramref name="max"/> caracteres, avisando.</summary>
    public static string Trim(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max), $"\n… (cortado: {text.Length - max} caracteres a mais)");

    internal static AuthoringException Describe(Exception ex) => ex switch
    {
        LlmOnlineConsentRequiredException => new OnlineConsentException(
            "O aceite dos modelos online não está registrado no motor-llm (ou foi revogado): nada foi enviado. Aceite em \"IA e modelos\" › Modelos online."),
        LlmUnavailableException => new AuthoringException("O motor-llm está fechado. Abra-o em \"IA e modelos\" e tente de novo.", ex),
        LlmException => new AuthoringException($"O motor-llm não respondeu ao pedido: {ex.Message}", ex),
        _ => new AuthoringException($"Falha na conversa com o motor-llm: {ex.Message}", ex),
    };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _session.CloseAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LlmException or OperationCanceledException or ObjectDisposedException)
        {
            // O motor saiu: a sessão expira sozinha.
        }

        if (_ownsClient)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
