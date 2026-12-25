using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>
/// Cliente de IA de um perfil (<c>ctx.Ai("visao")</c>): atalhos de uma linha e o pedido fluente
/// (<see cref="Request"/>/<see cref="Prompt"/>). Leve e sem estado: crie um por uso.
/// </summary>
/// <example>
/// <code>
/// var fala = await ctx.Ai().Prompt("O que o NPC responde?").WithContext().WithScreen().AskOrDefaultAsync("Hmm...", ct);
/// </code>
/// </example>
public sealed class AiClient
{
    internal AiClient(AiEnvironment environment, string? profile, string? source)
    {
        ArgumentNullException.ThrowIfNull(environment);
        Environment = environment;
        ProfileName = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
        Source = string.IsNullOrWhiteSpace(source) ? "" : source.Trim();
    }

    /// <summary>O perfil, resolvido nas configurações atuais.</summary>
    /// <exception cref="AiException">Perfil desconhecido.</exception>
    public AiProfile Profile => Environment.Settings.Resolve(ProfileName);

    /// <summary>O ambiente (sessão, memória, configurações).</summary>
    public AiEnvironment Environment { get; }

    /// <summary>O cliente do motor-llm (para chamadas diretas).</summary>
    /// <exception cref="AiException">Endereço do motor inválido.</exception>
    public MotorLlmClient Motor => Environment.Motor;

    /// <summary>Perfil pedido (nulo = o padrão do projeto, resolvido no envio).</summary>
    internal string? ProfileName { get; }

    /// <summary>Quem chama (rastro e freio dos avisos).</summary>
    internal string Source { get; }

    /// <summary>
    /// O modelo que responderia agora: se aceita imagem e se é online (o que se manda sai do computador). Nulo = não deu
    /// para saber (motor fechado, modelo fora da lista).
    /// </summary>
    public async Task<AiSight?> GetSightAsync(CancellationToken ct = default)
    {
        try
        {
            var models = await Environment.GetModelsAsync(ct: ct).ConfigureAwait(false);
            var wanted = Profile.Model;
            var model = string.IsNullOrWhiteSpace(wanted) ? models.FirstOrDefault(m => m.IsDefault) : AiEnvironment.FindModel(models, wanted);
            return model is null ? null : new AiSight(model.Name, model.Image, model.IsOnline);
        }
        catch (Exception ex) when (ex is AiException or LlmException)
        {
            return null;
        }
    }

    /// <summary>O motor está no ar? (Resposta guardada por alguns segundos; barato de chamar.) Nunca lança, exceto cancelamento.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            return await Motor.CheckAsync(ct).ConfigureAwait(false);
        }
        catch (AiException)
        {
            return false;
        }
    }

    /// <summary>
    /// O nome de um perfil que usa o modelo <paramref name="model"/> (nulo/vazio = o modelo padrão do ModBridge), para
    /// passar a <c>ctx.Ai(perfil)</c>, <c>.Profile(perfil)</c> ou a um cérebro: o perfil do manifesto com esse nome ou esse
    /// modelo, senão <c>modelo:&lt;nome&gt;</c>, criado na hora com os limites do perfil padrão. Regras em
    /// <see cref="AiSettings.ProfileForModel"/>. Nunca lança.
    /// </summary>
    /// <example>
    /// <code>
    /// var perfil = ctx.Ai().ProfileForModel(ctx.Options.Get("modelo", ""));   // opção "type": "ai-model"
    /// var fala = await ctx.Ai(perfil).AskOrDefaultAsync("Diga oi.", "Oi!", ct: ct);
    /// </code>
    /// </example>
    public string ProfileForModel(string? model) => Environment.Settings.ProfileForModel(model);

    /// <summary>Um pedido vazio (de uso único).</summary>
    public AiRequest Request() => new(this);

    /// <summary>Um pedido com o texto <paramref name="text"/> (= <c>Request().Prompt(text)</c>).</summary>
    public AiRequest Prompt(string text) => Request().Prompt(text);

    /// <summary>
    /// Uma conversa com histórico no motor (sessão <c>mb:&lt;sessão&gt;:&lt;nome&gt;</c>; continua depois de uma
    /// recarga do script). <paramref name="system"/> é somado ao system do perfil.
    /// </summary>
    public AiConversation Conversation(string name, string? system = null) => new(this, name, system);

    /// <summary>Pergunta e devolve o texto. <paramref name="system"/> é somado ao system do perfil.</summary>
    public Task<string> AskAsync(string prompt, string? system = null, CancellationToken ct = default) =>
        WithSystemText(Prompt(prompt), system).AskAsync(ct);

    /// <summary>Pede uma decisão tipada (JSON no esquema de <typeparamref name="T"/>, garantido pelo motor).</summary>
    public Task<T> DecideAsync<T>(string prompt, string? system = null, CancellationToken ct = default) =>
        WithSystemText(Prompt(prompt), system).DecideAsync<T>(ct);

    /// <summary>Pergunta sobre a tela do jogo (com o print da janela da sessão).</summary>
    public Task<string> LookAsync(string prompt, string? system = null, CancellationToken ct = default) =>
        WithSystemText(Prompt(prompt), system).WithScreen().AskAsync(ct);

    /// <summary>Pergunta; sem IA (motor fechado, erro, prazo), devolve <paramref name="fallback"/> e avisa no log.</summary>
    public Task<string> AskOrDefaultAsync(string prompt, string fallback, string? system = null, CancellationToken ct = default) =>
        WithSystemText(Prompt(prompt), system).AskOrDefaultAsync(fallback, ct);

    private static AiRequest WithSystemText(AiRequest request, string? system) =>
        string.IsNullOrWhiteSpace(system) ? request : request.AppendSystem(system);
}

/// <summary>O que o modelo em uso enxerga (<see cref="AiClient.GetSightAsync"/>).</summary>
/// <param name="Model">O modelo.</param>
/// <param name="Sees">Aceita imagem.</param>
/// <param name="Online">Roda fora do computador.</param>
public sealed record AiSight(string Model, bool Sees, bool Online);
