using System.Collections.Concurrent;
using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>
/// Clientes do motor-llm por endereço, um por processo (no contexto padrão: sobrevivem à recarga dos scripts).
/// <c>Get(null)</c> = <see cref="DefaultAddress"/> se definido, senão <see cref="MotorLlmClient.Shared"/>. Também guarda o
/// modelo de IA padrão do ModBridge (<see cref="DefaultModel"/>), que vale para o processo inteiro.
/// </summary>
public static class AiMotors
{
    /// <summary>Tamanho máximo do nome de um modelo (opção <c>ai-model</c>, modelo padrão do ModBridge).</summary>
    public const int MaxModelNameLength = 200;

    private static readonly ConcurrentDictionary<string, Lazy<MotorLlmClient>> Clients = new(StringComparer.OrdinalIgnoreCase);
    private static volatile string? s_defaultModel;

    /// <summary>Endereço usado quando o projeto não define um (testes e configuração global); nulo = resolução padrão.</summary>
    public static string? DefaultAddress { get; set; }

    /// <summary>
    /// O modelo de IA padrão do ModBridge (o do diálogo "IA e modelos" do Studio, <c>aiDefaultModel</c> do
    /// <c>studio.json</c>): todo perfil sem <c>model</c> (o <c>padrao</c>, o perfil de uma opção <c>ai-model</c> deixada
    /// no padrão) usa este modelo — <see cref="AiSettings.Resolve"/> o preenche. Nulo = o modelo padrão do motor-llm.
    /// Do processo inteiro (projetos do Studio, projeto ativo em segundo plano, teste de perfil); trocar vale no próximo
    /// pedido, sem recarregar nada. Espaços nas pontas saem; vazio vira nulo.
    /// </summary>
    public static string? DefaultModel
    {
        get => s_defaultModel;
        set => s_defaultModel = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>
    /// O modelo é ONLINE (protocolo v3 do motor-llm)? Modelo online tem o nome <c>provedor:modelo</c> (ex.:
    /// <c>anthropic:claude-haiku-5-5</c>, <c>openrouter:dono/modelo</c>); o nome de um modelo local é o da pasta dele, que
    /// nunca tem <c>:</c> no Windows. Com um modelo online, os dados do pedido saem do computador — só com o aceite
    /// registrado no motor (a fonte única do consentimento; sem ele o motor recusa e a reserva do perfil entra).
    /// </summary>
    /// <param name="model">O nome do modelo (nulo/vazio = o padrão, que não se sabe aqui: falso).</param>
    public static bool IsOnlineModel(string? model) => OnlineProviderOf(model) is not null;

    /// <summary>
    /// O provedor de um modelo online (<c>anthropic</c>, <c>openai</c>, <c>xai</c>, <c>nvidia</c>, <c>google</c>,
    /// <c>deepseek</c>, <c>minimax</c>, <c>zai</c>, <c>openrouter</c>…), em minúsculas; nulo num modelo local ou vazio.
    /// </summary>
    /// <param name="model">O nome do modelo.</param>
    public static string? OnlineProviderOf(string? model)
    {
        var text = (model ?? string.Empty).Trim();
        var colon = text.IndexOf(':');
        return colon <= 0 || colon == text.Length - 1 ? null : text[..colon].Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Confere o nome de um modelo escrito pelo usuário: tira os espaços das pontas; recusa quebra de linha e outros
    /// caracteres de controle e nomes com mais de <see cref="MaxModelNameLength"/> caracteres. Vazio é válido (= o
    /// modelo padrão).
    /// </summary>
    /// <param name="text">O nome (nulo = vazio).</param>
    /// <param name="model">O nome limpo (vazio se <paramref name="text"/> é vazio).</param>
    /// <param name="error">O motivo em pt-BR, se inválido.</param>
    public static bool TryNormalizeModelName(string? text, out string model, out string? error)
    {
        model = (text ?? string.Empty).Trim();
        error = null;
        if (model.Length > MaxModelNameLength)
        {
            error = $"o nome do modelo passa de {MaxModelNameLength} caracteres.";
            model = string.Empty;
            return false;
        }

        if (model.Any(char.IsControl))
        {
            error = "o nome do modelo não pode ter quebra de linha nem caracteres de controle.";
            model = string.Empty;
            return false;
        }

        return true;
    }

    /// <summary>
    /// O cliente do motor para <paramref name="address"/> (<c>pipe://nome</c> ou <c>tcp://host:porta</c>). Nulo/vazio =
    /// <see cref="DefaultAddress"/>; sem ele, <see cref="MotorLlmClient.Shared"/> (variável <c>MOTORLLM_ENDERECO</c>,
    /// pipe <c>motor-llm</c>, TCP 47950). Não conecta: a conexão acontece no primeiro uso.
    /// </summary>
    /// <exception cref="AiException">Endereço inválido.</exception>
    public static MotorLlmClient Get(string? address)
    {
        var text = string.IsNullOrWhiteSpace(address) ? DefaultAddress : address;
        if (string.IsNullOrWhiteSpace(text))
        {
            return MotorLlmClient.Shared;
        }

        if (!LlmAddress.TryParse(text, out var parsed))
        {
            throw new AiException($"Endereço do motor-llm inválido: \"{text}\". Use pipe://nome ou tcp://host:porta.");
        }

        var lazy = Clients.GetOrAdd(
            parsed.ToString(),
            static (_, a) => new Lazy<MotorLlmClient>(() => MotorLlmClient.Create(a), LazyThreadSafetyMode.ExecutionAndPublication),
            parsed);
        return lazy.Value;
    }
}
