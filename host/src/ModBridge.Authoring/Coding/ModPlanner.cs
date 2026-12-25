using System.Text;
using System.Text.Json;
using ModBridge.Authoring.Agents;
using ModBridge.Llm;
using ModBridge.Sdk;

namespace ModBridge.Authoring.Coding;

/// <summary>O que a conversa devolveu: uma pergunta ou o cartão (nunca os dois).</summary>
public sealed record ModPlan(ModQuestion? Question, ModCard? Card);

/// <summary>
/// A conversa antes de existir projeto: a IA faz no máximo <see cref="MaxQuestions"/> perguntas e propõe o cartão. Quem garante o
/// limite e confere as capacidades é o host: o que o jogo não tem sai do que o mod faz e entra no que não dá para fazer.
/// </summary>
public sealed class ModPlanner : IAsyncDisposable
{
    /// <summary>Perguntas por conversa.</summary>
    public const int MaxQuestions = 3;

    private const int MaxTests = 6;

    private readonly IReadOnlyList<ModExample> _examples;
    private readonly IReadOnlyDictionary<string, GameAbilities> _games;
    private readonly Action<AgentStep> _report;
    private MotorConversation? _conversation;
    private string? _game;
    private string _request = string.Empty;
    private int _asked;
    private ModQuestion? _question;
    private ModCard? _card;

    /// <summary>Uma conversa nova.</summary>
    /// <param name="examples">Os exemplos de onde o mod pode partir.</param>
    /// <param name="games">O que cada jogo sabe fazer agora.</param>
    /// <param name="report">Recebe cada passo.</param>
    public ModPlanner(IReadOnlyList<ModExample> examples, IReadOnlyDictionary<string, GameAbilities> games, Action<AgentStep> report)
    {
        _examples = examples;
        _games = games;
        _report = report;
    }

    /// <summary>O pedido inicial.</summary>
    /// <param name="request">O que o usuário quer.</param>
    /// <param name="game">O jogo escolhido na tela (nulo = a IA descobre ou pergunta).</param>
    /// <param name="choice">O modelo.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="OnlineConsentException">Modelo online sem o aceite: nada foi enviado.</exception>
    /// <exception cref="AuthoringException">Pedido vazio, motor fechado ou modelo que não montou o cartão.</exception>
    public async Task<ModPlan> StartAsync(string request, string? game, AgentModelChoice choice, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request))
        {
            throw new AuthoringException("Escreva o mod que você quer.");
        }

        if (!string.IsNullOrWhiteSpace(game) && !_games.ContainsKey(game))
        {
            throw new AuthoringException($"Jogo desconhecido: {game}.");
        }

        _game = string.IsNullOrWhiteSpace(game) ? null : _games[game].Game;
        _request = request.Trim();
        _conversation = await MotorConversation.OpenAsync(choice, "studio-criar-mod", BuildSystem(), ct).ConfigureAwait(false);
        _report(new AgentStep("status", _conversation.IsOnline
            ? $"Modelo online {_conversation.Model}: a conversa vai para o provedor (aceito em \"Modelos online\")."
            : $"Modelo local {_conversation.Model}: nada sai do computador."));
        return await TurnAsync(_request, ct).ConfigureAwait(false);
    }

    /// <summary>A resposta de uma pergunta, ou um ajuste no cartão.</summary>
    public Task<ModPlan> AnswerAsync(string answer, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            throw new AuthoringException("Escreva a resposta.");
        }

        _request += "\n" + answer.Trim(); // a escolha do exemplo olha a conversa inteira
        return TurnAsync(_card is null
            ? "Resposta do usuário: " + answer.Trim()
            : "O usuário quer mudar o cartão: " + answer.Trim() + "\nChame propor_mod de novo com o cartão inteiro.", ct);
    }

    private async Task<ModPlan> TurnAsync(string message, CancellationToken ct)
    {
        var conversation = _conversation ?? throw new AuthoringException("A conversa ainda não começou.");
        _question = null;
        _card = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var reply = await conversation.AskAsync(message, BuildTools(), null, ct).ConfigureAwait(false);
            if (_card is not null || _question is not null)
            {
                return new ModPlan(_card is null ? _question : null, _card);
            }

            // Modelos pequenos respondem em texto solto: cobra a ferramenta em vez de adivinhar o que ele quis dizer.
            if (!string.IsNullOrWhiteSpace(reply.Text))
            {
                _report(new AgentStep("text", reply.Text.Trim()));
            }

            message = _asked < MaxQuestions
                ? "O usuário só vê o que você manda pelas ferramentas. Chame perguntar (uma pergunta) ou propor_mod (o cartão)."
                : "Chame propor_mod agora: assuma o que faltar e diga isso no resumo.";
        }

        throw new AuthoringException("O modelo não conseguiu montar o cartão do mod. Tente descrever de outro jeito ou escolha um modelo maior.");
    }

    private LlmToolbox BuildTools()
    {
        var box = new LlmToolbox();
        MotorConversation.AddTool(box, _report, "perguntar",
            $"Faz UMA pergunta curta ao usuário (no máximo {MaxQuestions} na conversa). Só o que muda o mod de verdade.",
            """{"type":"object","properties":{"pergunta":{"type":"string"},"opcoes":{"type":"array","items":{"type":"string"},"description":"respostas prontas, até 4 (opcional)"}},"required":["pergunta"]}""",
            a => "Pergunta: " + MotorConversation.Arg(a, "pergunta"),
            (a, _) =>
            {
                if (_question is not null)
                {
                    throw new AuthoringException("Uma pergunta por vez: termine a resposta e espere o usuário.");
                }

                if (_asked >= MaxQuestions)
                {
                    throw new AuthoringException($"Você já fez {MaxQuestions} perguntas: chame propor_mod, assumindo o que faltar.");
                }

                var text = MotorConversation.Arg(a, "pergunta").Trim();
                if (text.Length == 0)
                {
                    throw new AuthoringException("Escreva a pergunta.");
                }

                _question = new ModQuestion(MotorConversation.Trim(text, 400), Texts(a, "opcoes", 4, 80), ++_asked, MaxQuestions);
                return Task.FromResult("Pergunta mostrada ao usuário. Termine a resposta agora: a resposta dele vem na próxima mensagem.");
            });

        MotorConversation.AddTool(box, _report, "propor_mod", "Mostra o cartão do mod ao usuário, que aprova ou pede mudanças.",
            """
            {"type":"object","properties":{
            "nome":{"type":"string","description":"nome curto do mod"},
            "jogo":{"type":"string","description":"id do jogo"},
            "resumo":{"type":"string","description":"uma ou duas frases"},
            "faz":{"type":"array","items":{"type":"string"},"description":"o que o mod faz, em frases curtas"},
            "nao_da":{"type":"array","items":{"type":"object","properties":{"o_que":{"type":"string"},"por_que":{"type":"string"}},"required":["o_que","por_que"]},"description":"partes do pedido que este jogo não permite"},
            "capacidades":{"type":"array","items":{"type":"string"},"description":"nomes das capacidades que o mod usa"},
            "exemplo":{"type":"string","description":"id do exemplo mais parecido, ou vazio"},
            "testes":{"type":"array","items":{"type":"object","properties":{"tipo":{"type":"string","enum":["chat","hora","clima"]},"valor":{"type":"string"}},"required":["tipo","valor"]},"description":"o que fazer no ensaio para o mod reagir"}},
            "required":["nome","jogo","resumo","faz","capacidades"]}
            """,
            a => "Cartão: " + MotorConversation.Arg(a, "nome"),
            (a, _) =>
            {
                _card = BuildCard(a);
                return Task.FromResult("Cartão mostrado ao usuário. Termine a resposta agora.");
            });
        return box;
    }

    private ModCard BuildCard(JsonElement a)
    {
        var id = MotorConversation.Arg(a, "jogo").Trim();
        if (!_games.TryGetValue(id, out var game))
        {
            throw new AuthoringException($"Jogo desconhecido: \"{id}\". Use um destes: {string.Join(", ", _games.Keys)}.");
        }

        if (_game is not null && !game.Game.Equals(_game, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthoringException($"O usuário escolheu o jogo {_game}: use esse.");
        }

        var name = MotorConversation.Trim(MotorConversation.Arg(a, "nome").ReplaceLineEndings(" ").Trim(), 60);
        var does = Texts(a, "faz", 12, 200);
        if (name.Length == 0 || does.Count == 0)
        {
            throw new AuthoringException("O cartão precisa de nome e de pelo menos uma coisa em \"faz\".");
        }

        var wanted = Texts(a, "capacidades", 60, 60).Distinct(StringComparer.Ordinal).ToList();
        var unknown = wanted.Where(c => !CapabilityNames.All.Contains(c, StringComparer.Ordinal)).ToList();
        if (unknown.Count > 0)
        {
            throw new AuthoringException($"Capacidades que não existem: {string.Join(", ", unknown)}. Copie os nomes da lista das instruções.");
        }

        var limits = new List<ModLimit>();
        if (a.TryGetProperty("nao_da", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            limits.AddRange(list.EnumerateArray()
                .Where(l => l.ValueKind == JsonValueKind.Object && MotorConversation.Arg(l, "o_que").Trim().Length > 0)
                .Take(10)
                .Select(l => new ModLimit(MotorConversation.Trim(MotorConversation.Arg(l, "o_que").Trim(), 200), MotorConversation.Trim(MotorConversation.Arg(l, "por_que").Trim(), 300))));
        }

        // A IA pode prometer demais: o que o jogo não declara vira limite, com o motivo real.
        limits.AddRange(wanted.Where(c => !game.Has(c)).Select(c => new ModLimit(
            GameAbilities.Describe(c),
            game.Supported ? $"o {game.Title} não oferece isso ao ModBridge ({c})" : $"o ModBridge ainda não funciona no {game.Title}")));

        var exampleId = MotorConversation.Arg(a, "exemplo").Trim();
        var example = _examples.FirstOrDefault(e => e.Id.Equals(exampleId, StringComparison.OrdinalIgnoreCase) && ModExamplePicker.Fits(e, game.Game))
                      ?? ModExamplePicker.Pick(_request + "\n" + string.Join('\n', does), game.Game, _examples);
        return new ModCard(
            name, game.Game, game.Title,
            MotorConversation.Trim(MotorConversation.Arg(a, "resumo").Trim(), 600),
            does, limits, wanted.Where(game.Has).ToList(), Tests(a), example?.Id, example?.Name, game.Supported, game.Live);
    }

    private static List<ModTest> Tests(JsonElement a)
    {
        if (!a.TryGetProperty("testes", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return list.EnumerateArray()
            .Where(t => t.ValueKind == JsonValueKind.Object)
            .Select(t => new ModTest(MotorConversation.Arg(t, "tipo").Trim().ToLowerInvariant(), MotorConversation.Trim(MotorConversation.Arg(t, "valor").Trim(), 200)))
            .Where(ModRehearsal.Accepts)
            .Take(MaxTests)
            .ToList();
    }

    private static List<string> Texts(JsonElement a, string name, int max, int length) =>
        a.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Where(i => i.ValueKind == JsonValueKind.String)
                .Select(i => MotorConversation.Trim(i.GetString()!.Trim(), length))
                .Where(t => t.Length > 0)
                .Take(max)
                .ToList()
            : [];

    private string BuildSystem()
    {
        var text = new StringBuilder($"""
            Você ajuda alguém que não programa a definir um mod para um jogo. Responda em português simples, sem falar de código.
            Entenda o pedido e chame propor_mod com o cartão. Pergunte (ferramenta perguntar, uma por vez, no máximo {MaxQuestions}) só se a
            resposta mudar o mod; se o pedido já basta, não pergunte nada. Detalhe pequeno você decide e conta no resumo.
            Não prometa o que o jogo não faz: compare com as listas abaixo e ponha em "nao_da" cada parte do pedido que não dá, com o motivo.
            Um mod do ModBridge é um script que lê e comanda o jogo por estas capacidades. Ele não cria modelos, texturas, itens novos,
            menus, lojas com janela nem missões; pode conversar por chat, guardar memória e estado e usar a IA local.
            Em "testes", ponha o que fazer no jogo simulado para o mod reagir: chat (o que o jogador escreveria), hora (dia ou noite) ou
            clima (clear, rain, thunder).

            """);
        if (_game is not null)
        {
            text.Append("O usuário já escolheu o jogo: ").Append(_game).AppendLine(".");
        }

        foreach (var game in _games.Values.Where(g => _game is null || g.Game == _game))
        {
            text.Append("\nJogo ").Append(game.Game).Append(" (").Append(game.Title).Append("): ");
            if (!game.Supported)
            {
                text.AppendLine("o ModBridge ainda não funciona nele.");
                continue;
            }

            text.AppendLine("sabe fazer:");
            foreach (var name in game.Names.Order(StringComparer.Ordinal))
            {
                text.Append("- ").Append(name).Append(": ").AppendLine(GameAbilities.Describe(name));
            }

            text.Append("NÃO sabe: ").AppendJoin("; ", game.Missing().Select(GameAbilities.Describe)).AppendLine(".");
        }

        text.Append("\nEm qualquer jogo: ").AppendJoin("; ", CapabilityNames.Bridge.Select(c => $"{c} = {GameAbilities.Describe(c)}")).AppendLine(".");
        text.AppendLine("\nExemplos de onde o mod pode partir (escolha o mais parecido, do mesmo jogo ou geral/ia/midia):");
        foreach (var example in _examples.Where(e => _game is null || ModExamplePicker.Fits(e, _game)))
        {
            text.Append("- ").Append(example.Id).Append(": ").Append(example.Name).Append(". ").AppendLine(MotorConversation.Trim(example.Description.ReplaceLineEndings(" "), 160).ReplaceLineEndings(" "));
        }

        return text.ToString();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_conversation is { } conversation)
        {
            _conversation = null;
            await conversation.DisposeAsync().ConfigureAwait(false);
        }
    }
}
