// PlayerMind — o cérebro de IA do Player IA (Skyrim): escolhe o PRÓXIMO PONTO de interesse. Acorda a cada 30 s (o
// Principal o acorda com o motivo "rumo") e com um pedido no chat começando por "ia," ("ia, vai ao bau"). Ferramentas:
// ir_ao_ponto(ponto) — só deixa a escolha para a utilidade aplicar (Compartilhado/Hero.cs) — e as do jogador
// (GameToolset.ForPlayer: olhar, andar, ativar...). Ele pensa enquanto anda: a utilidade nunca espera a IA.
// Sem o motor: o Fallback não escolhe nada e a utilidade segue a volta.

[Brain(BrainName, EveryMs = 0, WakeOn = ["player.chat"],
    Description = "O Player IA do Skyrim: escolhe o próximo ponto de interesse (porta, baú, praça) e entende pedidos no chat (\"ia, vai ao baú\").")]
public sealed class PlayerMind : Brain
{
    public const string BrainName = "jogador";

    private const string Silence = "-";

    /// <summary>Argumentos de ir_ao_ponto.</summary>
    /// <param name="Ponto">O nome do ponto de interesse.</param>
    public sealed record PointArgs(string Ponto);

    protected override string SystemPrompt =>
        "Você controla o personagem do jogador em Skyrim, explorando sozinho. A cada vez, escolha o PRÓXIMO PONTO de "
        + "interesse com a ferramenta ir_ao_ponto (prefira os que visitou menos) ou atenda o pedido do jogador. Não "
        + "invente pontos. Responda depois com uma frase curta em português (o que vai fazer), sem aspas; se não houver "
        + $"nada a dizer, responda \"{Silence}\".";

    protected override GameToolset? Tools(ScriptContext ctx) =>
        GameToolset.ForPlayer(ctx.Session)
            .Except("andar", "pular", "virar") // quem anda é a utilidade (Principal): a IA só escolhe o ponto
            .Add<PointArgs>("ir_ao_ponto", $"Escolhe o próximo ponto de interesse: {string.Join(", ", Hero.Points.Select(p => p.Name))}.",
                (a, ct) => Task.FromResult(Hero.Choose(a.Ponto) ? $"ok: o próximo ponto é {a.Ponto}" : $"erro: não conheço \"{a.Ponto}\""));

    protected override bool ShouldWake(ScriptContext ctx, GameEvent e) =>
        (e.GetString("message") ?? string.Empty).TrimStart().StartsWith("ia", StringComparison.OrdinalIgnoreCase);

    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => cycle.Trigger.Kind != BrainTriggerKinds.Start;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var said = cycle.Trigger.Event?.GetString("message")?.Trim();
        p.Context(GameContext.Default)
            .Note("Pontos de interesse", Hero.Describe(p.Ctx))
            .Note("Memória do jogador", p.Ctx.Memory(Hero.MemoryName).Describe(maxEpisodes: 4));
        p.Prompt(said is { Length: > 0 }
            ? $"O jogador pediu: \"{said}\". Atenda com ir_ao_ponto (ou outra ferramenta) e diga o que vai fazer."
            : "Escolha o próximo ponto de interesse com ir_ao_ponto.");
    }

    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var line = decision.Trim().Trim('"').Trim();
        if (line.Length > 0 && line != Silence)
        {
            ctx.Log.Info($"Player IA: {line}");
        }

        return Task.CompletedTask;
    }

    // Sem o motor: a utilidade segue a volta sozinha; um pedido "ia, vai ao <ponto>" ainda é atendido pelo nome.
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        var said = cycle.Trigger.Event?.GetString("message") ?? string.Empty;
        var point = Hero.Points.FirstOrDefault(p => said.Contains(p.Name, StringComparison.OrdinalIgnoreCase));
        return point is not null && Hero.Choose(point.Name) ? $"Sem a IA: vou a {point.Name}." : null;
    }
}
