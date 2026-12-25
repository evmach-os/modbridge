using System.Text.Json;
using ModBridge.Llm;
using ModBridge.Memory;
using ModBridge.Sdk;

namespace ModBridge.Ai;

/// <summary>
/// Pedido fluente de IA, de uso único. O script diz o que mandar (prompt, system, contexto, print) e recebe texto ou
/// uma decisão tipada; o pedido monta o texto, escolhe o perfil (com reserva), respeita prazo e limite e registra no
/// rastro.
/// </summary>
/// <remarks>
/// Texto enviado ao modelo (mensagem do usuário), nesta ordem:
/// <c>[Contexto do jogo]\n&lt;contexto&gt;\n\n[Memória de &lt;nome&gt;]\n&lt;memória&gt;\n\n[&lt;rótulo&gt;]\n&lt;texto&gt;\n\n…[Tela]\n…\n\n[Pedido]\n&lt;prompt&gt;</c>
/// (só o prompt, sem rótulos, quando não há blocos). System final = system do perfil (ou o de
/// <see cref="WithSystem"/>) + <c>"\n\n"</c> + cada <see cref="AppendSystem"/> (+ a dica das ferramentas, quando há).
/// </remarks>
/// <example>
/// <code>
/// var reacao = await ctx.Ai("rapido").Prompt("O jogador levou dano. Fugir, lutar ou ignorar?")
///     .WithContext(GameContext.Player | GameContext.Nearby)
///     .DecideOrDefaultAsync(new Reacao(Acao.Ignorar), ct);
/// </code>
/// </example>
public sealed partial class AiRequest
{
    private readonly AiClient _client;
    private readonly List<string> _prompt = [];
    private readonly List<string> _systemAppend = [];
    private readonly List<(string Label, string Text)> _blocks = [];
    private readonly List<Action<GameContextOptions>> _contextConfigure = [];
    private readonly List<ImageInput> _images = [];
    private readonly List<AudioInput> _audio = [];
    private readonly List<(CharacterMemory Memory, string? About)> _memories = [];
    private string? _systemReplace;
    private GameContext _contextParts;
    private bool _wantsContext;
    private bool _screen;
    private bool _screenRequired;
    private int _screenTokens;
    private bool _screenSave;
    private string? _conversation;
    private LlmToolbox? _tools;
    private GameToolset? _gameTools;
    private LlmParams? _params;
    private int? _maxTokens;
    private float? _temperature;
    private bool? _think;
    private int? _priority;
    private bool _replace;
    private TimeSpan? _timeout;
    private string? _profile;
    private string? _tag;
    private AiException? _deferred;

    internal AiRequest(AiClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _profile = client.ProfileName;
    }

    private AiEnvironment Env => _client.Environment;

    private string Source => _client.Source;

    /// <summary>O prompt montado (as partes de <see cref="Prompt"/> juntas com quebra de linha).</summary>
    internal string PromptText => string.Join("\n", _prompt).Trim();

    // ─── construção ───────────────────────────────────────────────────────────────────────────

    /// <summary>O pedido em si. Várias chamadas juntam o texto com quebra de linha.</summary>
    public AiRequest Prompt(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _prompt.Add(text.Trim());
        }

        return this;
    }

    /// <summary>Substitui o system do perfil (os de <see cref="AppendSystem"/> continuam somados).</summary>
    public AiRequest WithSystem(string text)
    {
        _systemReplace = text ?? "";
        return this;
    }

    /// <summary>Soma um texto ao system do perfil (separado por uma linha em branco).</summary>
    public AiRequest AppendSystem(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _systemAppend.Add(text.Trim());
        }

        return this;
    }

    /// <summary>
    /// Junta o contexto do jogo (<see cref="GameContextBuilder"/>): sessão, jogador, mundo, por perto, eventos recentes e
    /// notas, por padrão. Várias chamadas somam as partes; <paramref name="configure"/> ajusta raio, observador, JSON...
    /// </summary>
    public AiRequest WithContext(GameContext parts = GameContext.Default, Action<GameContextOptions>? configure = null)
    {
        _wantsContext = true;
        _contextParts |= parts;
        if (configure is not null)
        {
            _contextConfigure.Add(configure);
        }

        return this;
    }

    /// <summary>Um bloco de contexto livre com rótulo (<c>[Missão]</c>, <c>[Regras]</c>...), na ordem das chamadas.</summary>
    public AiRequest WithContext(string label, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _blocks.Add((CleanLabel(label, "Contexto"), text.Trim()));
        }

        return this;
    }

    /// <summary>Dados em JSON compacto (camelCase), num bloco com rótulo.</summary>
    public AiRequest WithFacts(object facts, string label = "Dados")
    {
        var clean = CleanLabel(label, "Dados");
        try
        {
            _blocks.Add((clean, AiJson.Serialize(facts)));
        }
        catch (Exception e) when (e is NotSupportedException or JsonException or InvalidOperationException or ArgumentException)
        {
            _deferred ??= new AiException($"Não foi possível converter os dados \"{clean}\" em JSON: {e.Message}", "error", _profile, e);
        }

        return this;
    }

    /// <summary>
    /// Junta a memória persistente do personagem: o bloco <c>[Memória de &lt;nome&gt;]</c>, logo depois do contexto do
    /// jogo, com o texto de <see cref="CharacterMemory.Describe"/> — resumo, fatos, a relação com
    /// <paramref name="about"/> e as lembranças ligadas ao texto do pedido (mais as recentes), montado no envio.
    /// </summary>
    /// <remarks>
    /// O bloco cabe no <see cref="AiProfile.ContextTokens"/> do perfil (≈ 4 caracteres por token, contado à parte do
    /// contexto do jogo): passou, vai com menos lembranças (8 → 4 → 2 → 1 → 0) e, se ainda passar, cortado. Memória nova
    /// também entra ("Nenhuma lembrança ainda.": a IA sabe que é o primeiro encontro). Várias memórias = um bloco cada; a
    /// mesma memória de novo só troca o <paramref name="about"/>. Para a IA também anotar, lembrar e mudar de opinião,
    /// junte as ferramentas da memória (<see cref="GameToolset.WithMemory"/>).
    /// </remarks>
    /// <param name="memory">A memória do personagem (<c>ctx.Memory("Lia")</c>).</param>
    /// <param name="about">Com quem o personagem fala (nome ou id, como nas relações da memória); nulo = ninguém em especial.</param>
    /// <example>
    /// <code>
    /// var lia = ctx.Memory("Lia");
    /// var fala = await ctx.Ai().Prompt($"{jogador} disse: \"{texto}\". O que a Lia responde?")
    ///     .WithContext().WithMemory(lia, about: jogador).AskOrDefaultAsync("Hm?", ct);
    /// </code>
    /// </example>
    public AiRequest WithMemory(CharacterMemory memory, string? about = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        var who = string.IsNullOrWhiteSpace(about) ? null : about.Trim();
        var index = _memories.FindIndex(m => ReferenceEquals(m.Memory, memory));
        if (index >= 0)
        {
            _memories[index] = (memory, who);
        }
        else
        {
            _memories.Add((memory, who));
        }

        return this;
    }

    /// <summary>
    /// Anexa o print da janela do jogo da sessão (JPEG, até 1280 px de largura). <paramref name="tokens"/> 0 = o
    /// <see cref="AiProfile.ImageTokens"/> do perfil. Sem captura possível, o pedido segue sem imagem (bloco
    /// <c>[Tela]</c> com o motivo e um aviso no log).
    /// </summary>
    public AiRequest WithScreen(int tokens = 0, bool saveFile = false)
    {
        _screen = true;
        _screenTokens = Math.Max(0, tokens);
        _screenSave = saveFile;
        return this;
    }

    /// <summary>
    /// O pedido não faz sentido sem o print de <see cref="WithScreen"/>: sem captura, lança
    /// <see cref="AiScreenUnavailableException"/> em vez de a IA responder sem ver.
    /// </summary>
    public AiRequest RequireScreen()
    {
        _screen = true;
        _screenRequired = true;
        return this;
    }

    /// <summary>Anexa uma imagem pronta.</summary>
    public AiRequest WithImage(LlmImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _images.Add(new ImageInput(image, null, null, 0));
        return this;
    }

    /// <summary>Anexa uma imagem codificada (PNG, JPEG, WebP...). <paramref name="tokens"/> 0 = o do perfil.</summary>
    public AiRequest WithImage(byte[] encoded, int tokens = 0)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        _images.Add(new ImageInput(null, encoded, null, Math.Max(0, tokens)));
        return this;
    }

    /// <summary>Anexa uma imagem de um arquivo (lido no envio). <paramref name="tokens"/> 0 = o do perfil.</summary>
    public AiRequest WithImageFile(string path, int tokens = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _images.Add(new ImageInput(null, null, path, Math.Max(0, tokens)));
        return this;
    }

    /// <summary>Anexa um áudio WAV.</summary>
    /// <remarks>Nota: o motor ainda não aceita áudio; o pedido termina em <see cref="AiNotSupportedException"/>.</remarks>
    public AiRequest WithAudio(byte[] wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        _audio.Add(new AudioInput(wav, null));
        return this;
    }

    /// <summary>Anexa um clipe de áudio do bridge (usa <c>clip.Data</c> ou lê <c>clip.Path</c>).</summary>
    /// <remarks>Nota: o motor ainda não aceita áudio; o pedido termina em <see cref="AiNotSupportedException"/>.</remarks>
    public AiRequest WithAudioClip(AudioClipInfo clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _audio.Add(clip.HasData ? new AudioInput(clip.Data, null) : new AudioInput(null, clip.Path));
        return this;
    }

    /// <summary>Histórico no motor: sessão <c>mb:&lt;sessão&gt;:&lt;nome&gt;</c> (sobrevive à recarga do script).</summary>
    public AiRequest InConversation(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _conversation = name.Trim();
        return this;
    }

    /// <summary>Ferramentas próprias (a IA pode chamá-las antes de responder).</summary>
    public AiRequest WithTools(LlmToolbox tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = tools;
        return this;
    }

    /// <summary>
    /// Ferramentas de jogo (andar, falar, atacar...) e da memória (<see cref="GameToolset.WithMemory"/>). Cada uso fica
    /// em <see cref="AiResult.ToolCalls"/> e no rastro.
    /// </summary>
    public AiRequest WithGameTools(GameToolset tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _gameTools = tools;
        return this;
    }

    /// <summary>Parâmetros de geração; o que não for nulo sobrepõe o perfil, campo a campo.</summary>
    public AiRequest Params(LlmParams parameters)
    {
        _params = parameters;
        return this;
    }

    /// <summary>Teto de tokens da resposta.</summary>
    public AiRequest MaxTokens(int n)
    {
        _maxTokens = n > 0 ? n : null;
        return this;
    }

    /// <summary>Temperatura (0 = sempre a resposta mais provável).</summary>
    public AiRequest Temperature(float t)
    {
        _temperature = t;
        return this;
    }

    /// <summary>Liga (ou desliga) o raciocínio antes da resposta.</summary>
    public AiRequest Think(bool on = true)
    {
        _think = on;
        return this;
    }

    /// <summary>Prioridade na fila do motor (maior sai antes).</summary>
    public AiRequest Priority(int p)
    {
        _priority = p;
        return this;
    }

    /// <summary>Numa conversa: cancela a geração em curso (ou na fila) dela e responde só a este pedido.</summary>
    public AiRequest ReplacePrevious(bool on = true)
    {
        _replace = on;
        return this;
    }

    /// <summary>Prazo deste pedido (no lugar do <see cref="AiProfile.Timeout"/>).</summary>
    public AiRequest Timeout(TimeSpan t)
    {
        _timeout = t;
        return this;
    }

    /// <summary>Troca o perfil antes de enviar.</summary>
    public AiRequest Profile(string name)
    {
        _profile = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        return this;
    }

    /// <summary>Marca que aparece no rastro.</summary>
    public AiRequest Tag(string tag)
    {
        _tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        return this;
    }

    // ─── terminais ────────────────────────────────────────────────────────────────────────────

    /// <summary>Envia e devolve o texto da resposta.</summary>
    /// <exception cref="AiException">Motor fechado, perfil sem serviço, prazo, limite ou erro do modelo.</exception>
    public async Task<string> AskAsync(CancellationToken ct = default) =>
        (await SendAsync(ct).ConfigureAwait(false)).Text;

    /// <summary>
    /// Envia e devolve a decisão como <typeparamref name="T"/> (o motor só deixa o modelo escrever JSON válido no
    /// esquema do tipo; nomes em camelCase, enums por nome).
    /// </summary>
    /// <exception cref="AiException">Como em <see cref="AskAsync"/>, ou a resposta não virou <typeparamref name="T"/>.</exception>
    public async Task<T> DecideAsync<T>(CancellationToken ct = default)
    {
        var (_, value) = await ExecuteAsync<T>(CallMode.Json, null, null, ct).ConfigureAwait(false);
        return value!;
    }

    /// <summary>Envia e devolve o resultado completo (texto, perfil, modelo, ferramentas, métricas, rastro).</summary>
    /// <exception cref="AiException">Como em <see cref="AskAsync"/>.</exception>
    public async Task<AiResult> SendAsync(CancellationToken ct = default)
    {
        var (result, _) = await ExecuteAsync<string>(CallMode.Text, null, null, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Envia e devolve a resposta em pedaços, assim que saem (o último traz a resposta inteira).</summary>
    /// <exception cref="AiException">Como em <see cref="AskAsync"/> (a reserva só vale antes do 1º pedaço).</exception>
    public IAsyncEnumerable<LlmDelta> StreamAsync(CancellationToken ct = default) => StreamCoreAsync(ct);

    /// <summary>Como <see cref="AskAsync"/>; sem IA, devolve <paramref name="fallback"/> (aviso no log, no máximo 1/min).</summary>
    public async Task<string> AskOrDefaultAsync(string fallback, CancellationToken ct = default)
    {
        try
        {
            return await AskAsync(ct).ConfigureAwait(false);
        }
        catch (AiException e)
        {
            WarnFallback(e);
            return fallback;
        }
    }

    /// <summary>Como <see cref="DecideAsync{T}"/>; sem IA, devolve <paramref name="fallback"/> (aviso no log, no máximo 1/min).</summary>
    public async Task<T> DecideOrDefaultAsync<T>(T fallback, CancellationToken ct = default)
    {
        try
        {
            return await DecideAsync<T>(ct).ConfigureAwait(false);
        }
        catch (AiException e)
        {
            WarnFallback(e);
            return fallback;
        }
    }

    /// <summary>
    /// O system e o texto que iriam ao modelo, sem enviar e sem tirar o print (<c>[Tela]</c> mostra
    /// <c>(print será anexado)</c>). O contexto do jogo é montado de verdade.
    /// </summary>
    public async Task<string> PreviewAsync(CancellationToken ct = default)
    {
        var profile = Env.Settings.Resolve(_profile);
        var prepared = await PrepareAsync(profile, preview: true, ct).ConfigureAwait(false);
        return $"SYSTEM:\n{ComposeSystem(profile)}\n\nUSUÁRIO:\n{prepared.UserText}";
    }

    private void WarnFallback(AiException e) =>
        Env.WarnThrottled(Source, "reserva", $"IA ({e.Outcome}): {e.Message} Usando o valor reserva.");

    private static string CleanLabel(string? label, string fallback)
    {
        var clean = (label ?? "").Replace('[', ' ').Replace(']', ' ').ReplaceLineEndings(" ").Trim();
        return clean.Length == 0 ? fallback : clean;
    }

    private enum CallMode
    {
        Text,
        Json,
    }

    private sealed record ImageInput(LlmImage? Image, byte[]? Bytes, string? Path, int Tokens);

    private sealed record AudioInput(byte[]? Wav, string? Path);
}
