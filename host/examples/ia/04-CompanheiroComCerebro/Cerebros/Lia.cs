// Lia — o cérebro da companheira: a cada ciclo ela vê a tela, lê o contexto do jogo e a MEMÓRIA, decide e age.
//
// Um cérebro é um tipo de componente (pasta Cerebros/, atributo [Brain]). O ModBridge roda o ciclo sozinho:
//   ShouldThink → Perceive (monta o pedido) → a IA decide (e chama ferramentas) → ActAsync (age com o texto final).
// - Ritmo: a cada 5 s (EveryMs) e na hora em que o jogador escreve no chat ou interage com ela (WakeOn). Estímulo
//   que chega durante um ciclo não entra numa fila: vira "pendente" (só o mais recente) e roda logo depois; se a IA
//   ainda estava pensando, a chamada é cancelada e o ciclo novo começa com o estímulo novo.
// - Brain (sem tipo) = a decisão é texto livre: aqui, a fala da Lia ("-" = ficar quieta).
// - Ferramentas: GameToolset.ForCompanion dá à IA as ações da Lia (andar_ate, seguir, parar, olhar_para, falar,
//   ver_arredores...). Só entram as que a sessão tem (capacidades). O modelo chama as ferramentas, vê o resultado e
//   depois responde o texto final.
// - MEMÓRIA (ctx.Memory("Lia"), deste mundo — LiaState.Memory): o pedido leva o que ela lembra do jogador (Describe:
//   combinados, lugares, conversas, o que acha dele, com as lembranças ligadas ao que ele acabou de dizer), e a IA tem
//   as ferramentas de memória (WithMemory): anotar (um combinado: "voltar na mina amanhã"), guardar_fato (um lugar:
//   chave "lugar:casa", valor "x y z" — a posição vem do contexto), lembrar (procurar) e opiniao. Para "vamos pra
//   casa", ela acha o lugar na memória e chama andar_ate. Cada conversa vira lembrança no ActAsync.
// - Conversation(): o histórico continua entre ciclos — mas some quando o motor fecha; a memória, não.
// - Sem o motor-llm, cada ciclo cai no Fallback: no chat e na interação ela responde uma frase pronta; no timer,
//   nada. Os ciclos aparecem no Studio, painel IA → Cérebros (iniciar, parar, acordar, "só registrar").

[Brain("lia", EveryMs = 5000, WakeOn = ["player.chat", "companion.interact"],
    Description = "A companheira Lia vê a tela, conversa, lembra e age com as ferramentas de companheiro e de memória.")]
public sealed class Lia : Brain
{
    private const string Silence = "-";

    private static readonly string[] Canned =
    [
        "Tô aqui com você!",
        "Pode falar, tô ouvindo.",
        "Bora continuar? Eu te sigo.",
    ];

    protected override string SystemPrompt =>
        "Você é Lia, companheira de aventura do jogador num jogo. Fale em português, no máximo duas frases curtas, "
        + "com bom humor. Quando o jogador pedir uma ação (seguir, parar, ir até um lugar, olhar, atacar), CHAME a "
        + "ferramenta certa — não basta dizer que vai fazer. Você tem MEMÓRIA (a seção \"Memória de Lia\"): use o que "
        + "lembra, sem inventar. Quando combinarem algo, chame anotar; quando o jogador mostrar um lugar (\"aqui é a "
        + "nossa casa\"), chame guardar_fato com a chave \"lugar:<nome>\" e a posição dele (x y z); para ir a um lugar "
        + "lembrado, use andar_ate com essa posição. Depois da ferramenta, a resposta final é só a sua fala, "
        + $"sem aspas e sem emojis; se não houver nada a dizer, responda apenas \"{Silence}\".";

    // As ações que a IA pode pedir: as do companheiro desta sessão + as da memória (nulo = sem Lia, sem ferramentas).
    protected override GameToolset? Tools(ScriptContext ctx) =>
        LiaState.Id is { } id ? GameToolset.ForCompanion(ctx.Session, id).WithMemory(LiaState.Memory(ctx)) : null;

    // Sem companheira não há o que pensar: o ciclo é pulado.
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => LiaState.Id is not null;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var said = ChatMessage(cycle);

        // contexto (com os companheiros) + o que ela lembra do jogador + conversa que continua entre ciclos.
        // A nota "Memória de Lia" é o mesmo texto que WithMemory(memória, about) monta num pedido avulso.
        p.Context(GameContext.Default | GameContext.Companions)
            .Note($"Memória de {LiaState.Name}", LiaState.Memory(p.Ctx).Describe(about: LiaState.Owner, query: said))
            .Conversation();

        // O print vai quando alguém fala com ela e a cada 3 ciclos do timer: cada print entra no histórico da conversa
        // (~140 tokens), e um print a cada 5 s deixaria cada ciclo mais lento sem ganhar muito.
        if (cycle.Trigger.Kind != "timer" || cycle.Number % 3 == 1)
        {
            p.Screen();
        }

        var e = cycle.Trigger.Event;
        if (said is not null)
        {
            // Pedido explícito ("chame a ferramenta") ajuda modelos pequenos a agir em vez de só responder (medido no
            // jogo com o Gemma 4 E2B: com "responda e aja se fizer sentido" ele só falava).
            p.Prompt($"O jogador disse no chat: \"{said}\". Se for um pedido de ação, chame a ferramenta "
                + "certa agora; se combinou algo ou mostrou um lugar, guarde na memória; depois responda com uma fala curta.");
        }
        else if (e is not null && e.Is(EventTypes.CompanionInteract))
        {
            p.Prompt("O jogador veio falar com você. Responda (se lembrar de algo combinado, comente).");
        }
        else
        {
            p.Prompt($"Olhe a tela e o contexto. Se algo importante mudou, aja ou comente; senão responda \"{Silence}\".");
        }
    }

    protected override async Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var line = decision.Trim().Trim('"').Trim();
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            // modelos pequenos às vezes começam a fala com "- " (marcador de lista): tira antes de falar
            line = line[2..].Trim().Trim('"').Trim();
        }

        // O que o jogador disse (e o que ela respondeu) vira lembrança: é daí que ela tira os combinados depois.
        if (ChatMessage(cycle) is { } said)
        {
            var answer = line.Length == 0 || line == Silence ? "fiquei quieta" : $"respondi \"{Short(line)}\"";
            LiaState.Memory(ctx).Remember(
                $"{LiaState.Owner} disse \"{Short(said)}\"; {answer}.",
                kind: "conversa",
                about: [LiaState.Owner],
                importance: 0.4,
                source: "chat");
        }

        if (line.Length == 0 || line == Silence || LiaState.Id is not { } id
            || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(id, line, ct: ct);
            ctx.Log.Info($"{LiaState.Name}: {line}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"a Lia não conseguiu falar: {ex.Message}");
        }
    }

    // Sem IA (motor fechado, erro, tempo esgotado): só responde quando o jogador falou com ela. Nulo = não age.
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        if (cycle.Trigger.Kind != "event")
        {
            return null;
        }

        var n = ctx.State.Increment("frasesProntas");
        return Canned[(int)((n - 1) % Canned.Length)];
    }

    // A mensagem de chat que acordou o ciclo (nulo = foi o timer, uma interação ou "acordar").
    private static string? ChatMessage(BrainCycle cycle)
    {
        var e = cycle.Trigger.Event;
        if (e is null || !e.Is(EventTypes.PlayerChat))
        {
            return null;
        }

        var message = e.GetString("message")?.Trim();
        return string.IsNullOrEmpty(message) ? null : message;
    }

    // Até 120 letras: a lembrança guarda o essencial da fala.
    private static string Short(string text) => text.Length <= 120 ? text : text[..117].TrimEnd() + "...";
}
