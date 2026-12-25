// Companheira — o cérebro de IA da Brisa: conversa no chat LEMBRANDO da aventura deste personagem.
//
// - Acorda com o chat que não é comando ("!..."), e não pensa enquanto o jogo segura a Brisa (cena, diálogo, queda:
//   extra["control"] = "game") — o jogo responderia UNAVAILABLE a qualquer ferramenta.
// - Perceive: o contexto do jogo + a memória deste personagem (Describe) + os lugares e as missões em andamento.
// - Ferramentas: as da companheira (GameToolset.ForCompanion — no protocolo 1.9, esperar, interagir, usar_habilidade e
//   mudar_aparencia aparecem sozinhas com as capacidades) e as de memória (WithMemory: anotar, lembrar, guardar_fato,
//   opiniao). Andar/atacar "crus" ficam de fora: o corpo segue o jogador.
// - Sem o motor: uma frase pronta (só para quem falou com ela).

[Brain("brisa", EveryMs = 0, WakeOn = ["player.chat"],
    Description = "A Brisa conversa lembrando da aventura deste personagem (lugares, missões, escolhas) e usa as ferramentas de companheira e de memória.")]
public sealed class Companheira : Brain
{
    private const string Silence = "-";

    private static readonly string[] Canned =
    [
        "Estou aqui. Para onde agora?",
        "Pode falar, estou ouvindo.",
        "Ainda lembro de tudo, se quiser saber: !missoes, !locais.",
    ];

    protected override string SystemPrompt =>
        $"Você é {Chronicle.MemoryName}, companheira de aventura do jogador em Skyrim. Fale em português, no máximo duas "
        + "frases curtas, com o jeito de uma aventureira: direta, leal, com humor seco. Você tem MEMÓRIA deste personagem "
        + "(lugares por onde passaram, missões, escolhas nos diálogos): use-a e nunca invente lembranças. Quando pedirem "
        + "uma ação (esperar, abrir a porta, curar, trocar de roupa), CHAME a ferramenta. Quando combinarem algo, anote. "
        + $"A resposta final é só a sua fala, sem aspas; se não houver nada a dizer, responda \"{Silence}\".";

    protected override GameToolset? Tools(ScriptContext ctx) =>
        Companion.Id is { } id
            ? GameToolset.ForCompanion(ctx.Session, id)
                .Except("andar_ate", "seguir", "parar", "parar_de_seguir", "atacar", "limpar_alvo", "pegar_item", "entregar_item", "falar")
                .WithMemory(Chronicle.Memory(ctx))
            : null;

    protected override bool ShouldWake(ScriptContext ctx, GameEvent e)
    {
        var message = e.GetString("message")?.Trim();
        return !string.IsNullOrEmpty(message) && !message.StartsWith('!') && !message.StartsWith('/');
    }

    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        cycle.Trigger.Kind == BrainTriggerKinds.Event && Companion.Id is not null;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var said = cycle.Trigger.Event?.GetString("message")?.Trim() ?? string.Empty;
        var quests = Chronicle.Quests(p.Ctx);
        var places = Chronicle.Places(p.Ctx);
        p.Context(GameContext.Default | GameContext.Companions)
            .Note($"Memória de {Chronicle.MemoryName} (este personagem)", Chronicle.Memory(p.Ctx).Describe(query: said))
            .Note("Agora", $"Missões em andamento: {(quests.Count == 0 ? "nenhuma" : string.Join("; ", quests))}. "
                           + $"Lugares: {(places.Count == 0 ? "nenhum ainda" : string.Join(", ", places.Take(5)))}.")
            .Conversation()
            .Prompt($"O jogador disse: \"{said}\". Se for um pedido de ação, chame a ferramenta; depois responda curto.");
    }

    protected override async Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var line = decision.Trim().Trim('"').Trim();
        var said = cycle.Trigger.Event?.GetString("message")?.Trim();
        if (said is { Length: > 0 } && line.Length > 0 && line != Silence)
        {
            Chronicle.Memory(ctx).Remember($"Conversamos: \"{Short(said)}\" — respondi \"{Short(line)}\".", kind: "conversa", importance: 0.35, source: "chat");
        }

        if (line.Length > 0 && line != Silence)
        {
            await Companion.SayAsync(ctx, line);
        }
    }

    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        if (cycle.Trigger.Kind != BrainTriggerKinds.Event)
        {
            return null;
        }

        var n = ctx.State.Increment("frasesProntas");
        return Canned[(int)((n - 1) % Canned.Length)];
    }

    private static string Short(string text) => text.Length <= 100 ? text : text[..97].TrimEnd() + "...";
}
