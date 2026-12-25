// GreetPlayer — ação síncrona "saudar": o guarda fala com o jogador, com tempo de espera entre saudações.
//
// Síncrona porque só DECIDE na hora (pode falar agora? qual frase?) e DISPARA os comandos com ctx.Fire, sem
// esperar o jogo. O momento da última saudação fica no ctx.State desta ação (sobrevive ao hot reload): o guarda não
// repete "olá" a cada vez que o jogador entra e sai do raio.
//
// Argumento opcional "despedida" (true = frase de despedida em vez de saudação). Sem argumentos (botão "Executar
// ação" do Studio), é uma saudação normal.
// Animação: "happy" (partículas de aldeão feliz no Minecraft). Outras genéricas do mod: "wave", "celebrate",
// "love", "angry", "jump"... (docs/jogos/minecraft/README.md, npc.animation).

[Action(GuardDuty.GreetAction, Description = "O guarda cumprimenta o jogador (ou se despede, com despedida = true).")]
public sealed class GreetPlayer : ISyncAction
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(20);

    private static readonly string[] Greetings =
    [
        "Alto lá! Ah, é você. Bom te ver por aqui.",
        "Tudo calmo no posto. Pode passar!",
        "Cuidado lá fora: ouvi zumbis rondando à noite.",
        "Bem-vindo, viajante!",
    ];

    private static readonly string[] Farewells =
    [
        "Até mais! Vou voltar à ronda.",
        "Boa viagem!",
        "Fique de olho nos creepers.",
    ];

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var guardId = GuardDuty.GuardId;
        if (guardId is null)
        {
            ctx.Log.Info("não há guarda de serviço para saudar.");
            return;
        }

        var farewell = args.Get("despedida", false);
        var key = farewell ? "ultimaDespedida" : "ultimaSaudacao";
        var now = DateTimeOffset.UtcNow;
        if (ctx.State.TryGet<DateTimeOffset>(key, out var last) && now - last < Cooldown)
        {
            ctx.Log.Debug($"{(farewell ? "despedida" : "saudação")} em espera (faz só {(now - last).TotalSeconds:0} s).");
            return;
        }

        ctx.State.Set(key, now);
        var lines = farewell ? Farewells : Greetings;
        var count = ctx.State.Increment(farewell ? "despedidas" : "saudacoes");
        var line = lines[(int)((count - 1) % lines.Length)];

        var caps = ctx.Session.Capabilities;
        var ct = ctx.CancellationToken;
        if (caps.Has(CapabilityNames.NpcSay))
        {
            ctx.Fire(() => GuardDuty.TrySayAsync(ctx, guardId, line, ct), "falar");
        }
        else
        {
            ctx.Log.Info($"{GuardDuty.GuardName}: \"{line}\"");
        }

        if (!farewell && caps.Has(CapabilityNames.NpcAnimation))
        {
            ctx.Fire(() => GuardDuty.TryAnimateAsync(ctx, guardId, "happy", ct), "animação");
        }
    }
}
