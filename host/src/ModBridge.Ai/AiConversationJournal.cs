using System.Globalization;
using System.Text;
using ModBridge.Memory;

namespace ModBridge.Ai;

/// <summary>
/// Diário local de uma conversa (<see cref="AiRequest.InConversation"/>): as últimas trocas e o resumo das anteriores.
/// Quando a conversa passa do teto de tokens do perfil, em vez de só recomeçar do system (e esquecer os assuntos),
/// as trocas viram um resumo curto feito pelo motor ("compactação"), que entra no system da sessão nova e — com
/// <see cref="AiRequest.WithMemory"/> — também vira lembrança na memória do personagem.
/// </summary>
internal sealed class AiConversationJournal
{
    /// <summary>Trocas guardadas para o próximo resumo.</summary>
    internal const int MaxExchanges = 40;

    /// <summary>Tamanho máximo de cada lado de uma troca no diário.</summary>
    internal const int MaxLineChars = 300;

    /// <summary>Tamanho máximo do resumo.</summary>
    internal const int MaxSummaryChars = 1000;

    private readonly object _gate = new();
    private readonly List<(string User, string Answer)> _exchanges = [];
    private string? _summary;
    private Task? _pending;

    /// <summary>O resumo das trocas que já saíram da sessão do motor (nulo = nada compactado ainda).</summary>
    public string? Summary
    {
        get
        {
            lock (_gate)
            {
                return _summary;
            }
        }
    }

    /// <summary>Registra uma troca (o pedido sem o contexto do jogo e a resposta final).</summary>
    public void Add(string user, string answer)
    {
        var u = Clip(user);
        var a = Clip(answer);
        if (u.Length == 0 && a.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _exchanges.Add((u, a));
            while (_exchanges.Count > MaxExchanges)
            {
                _exchanges.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Começa a compactação em segundo plano (uma por vez): as trocas guardadas e o resumo anterior viram o resumo novo.
    /// Sem trocas, não faz nada.
    /// </summary>
    public void StartCompaction(AiEnvironment env, string conversation, string profile, CharacterMemory? memory)
    {
        string? previous;
        List<(string User, string Answer)> exchanges;
        lock (_gate)
        {
            if (_exchanges.Count == 0 || _pending is { IsCompleted: false })
            {
                return;
            }

            previous = _summary;
            exchanges = [.. _exchanges];
            _exchanges.Clear();
            _pending = Task.Run(() => CompactAsync(env, conversation, profile, memory, previous, exchanges));
        }
    }

    /// <summary>Espera a compactação em andamento (no máximo <paramref name="limit"/>); nunca lança.</summary>
    public async Task WaitAsync(TimeSpan limit, CancellationToken ct)
    {
        Task? pending;
        lock (_gate)
        {
            pending = _pending;
        }

        if (pending is null || pending.IsCompleted)
        {
            return;
        }

        try
        {
            await pending.WaitAsync(limit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // segue sem o resumo novo; ele entra no pedido seguinte
        }
    }

    private async Task CompactAsync(
        AiEnvironment env,
        string conversation,
        string profile,
        CharacterMemory? memory,
        string? previous,
        List<(string User, string Answer)> exchanges)
    {
        try
        {
            var text = new StringBuilder();
            foreach (var (user, answer) in exchanges)
            {
                if (user.Length > 0)
                {
                    text.Append("Pedido: ").AppendLine(user);
                }

                if (answer.Length > 0)
                {
                    text.Append("Resposta: ").AppendLine(answer);
                }
            }

            var request = env.For(profile, CompactionSource).Request()
                .WithSystem(CompactionSystem)
                .WithContext("Resumo anterior", string.IsNullOrWhiteSpace(previous) ? "(nenhum)" : previous)
                .WithContext("Trocas recentes, da mais antiga à mais nova", text.ToString().TrimEnd())
                .Prompt($"Escreva o novo resumo da conversa \"{conversation}\" em até {MaxSummaryChars} caracteres.")
                .MaxTokens(450)
                .Temperature(0.2f)
                .Think(false)
                .Tag("compactação de " + conversation)
                .Timeout(TimeSpan.FromSeconds(60));
            var result = await request.SendAsync(CancellationToken.None).ConfigureAwait(false);
            var summary = Shorten(result.Text);
            if (summary.Length == 0)
            {
                return;
            }

            lock (_gate)
            {
                _summary = summary;
            }

            env.Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"IA: conversa \"{conversation}\" compactada ({exchanges.Count} trocas → resumo de {summary.Length} caracteres)."));
            memory?.Remember("Resumo da conversa: " + summary, kind: "resumo-conversa", importance: 0.6, source: "ia");
        }
        catch (Exception ex)
        {
            // sem motor/erro: as trocas se perdem como antes (a conversa só recomeça do system)
            env.Log.Debug($"IA: não deu para compactar a conversa \"{conversation}\": {ex.Message}");
        }
    }

    /// <summary>Fonte das chamadas de compactação no rastro.</summary>
    internal const string CompactionSource = "compactação";

    private const string CompactionSystem =
        "Você resume conversas de um personagem de jogo para ele continuar a conversa depois sem perder o fio. " +
        "Mantenha: pedidos ainda pendentes, combinados e promessas, nomes de pessoas e lugares, gostos e preferências, " +
        "decisões tomadas e o assunto atual. Corte cumprimentos e repetições. Escreva em português do Brasil, em frases " +
        "curtas, na terceira pessoa, sem inventar nada que não esteja nas trocas.";

    private static string Clip(string? text)
    {
        var t = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return t.Length <= MaxLineChars ? t : t[..MaxLineChars] + "…";
    }

    private static string Shorten(string? text)
    {
        var t = (text ?? string.Empty).Trim();
        if (t.Length <= MaxSummaryChars)
        {
            return t;
        }

        var cut = t.LastIndexOfAny(['.', '!', '?'], MaxSummaryChars - 1);
        return cut > MaxSummaryChars / 2 ? t[..(cut + 1)] : t[..MaxSummaryChars] + "…";
    }
}
