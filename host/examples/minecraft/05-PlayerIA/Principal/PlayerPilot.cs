// PlayerPilot — ação principal: o LAÇO do Player IA. Começa sozinho ao rodar o projeto e só para com o botão Parar do
// Studio (que cancela o plano, manda o jogo largar tudo e solta as teclas — Conexoes/PilotLink.cs).
//
// No começo (OnStart): registra as habilidades e as condições (Compartilhado/PlayerSkills.cs) e a receita em código
// (Compartilhado/PlayerPlans.cs; as JSON de Planos/ o ModBridge lê sozinho), assina os eventos dos planos, acha o
// jogador e conta o progresso da última sessão (memória "Jogador").
//
// A cada tique (50 ms), cada coisa no seu ritmo:
// - 1 s:  ESTADO — vida, posição, inventário e fome (Hero.RefreshAsync);
// - 5 s:  HORA — dia, entardecer, noite e o dia do jogo;
// - sempre: o REFLEXO TEM A VEZ — se o reflexo de combate está agindo e o piloto automático está dirigindo, manda parar
//   (o passo do plano espera a calma e retoma);
// - sempre: PERGUNTAS do nível 4 — responde sozinho (PlayerGoals.AnswerQuestions: sim se mantém o objetivo);
// - 3 s (ou na hora, quando um plano acaba ou a IA decide): a UTILIDADE — "o que fazer agora" (PlayerGoals.Cycle);
// - 30 s: o PROGRESSO na memória ("tenho picareta de pedra; faltam 3 ferros...").
// Nenhum passo segura o tique por muito tempo: o trabalho longo roda nos planos (em segundo plano), e um "não" do jogo
// vira aviso no log, nunca erro de script.

public sealed class PlayerPilot : ModScript
{
    private const string GreetedKey = "saudacaoMs";

    private Action<PlanEvent>? _onPlan;
    private bool _greeted;

    public override async Task OnStart(ScriptContext ctx)
    {
        PlayerSkills.Register(ctx);
        PlayerPlans.Register(ctx);
        _onPlan = e => PlayerGoals.OnPlanEvent(ctx, e);
        ctx.Plans.Changed += _onPlan;

        ctx.Log.Info($"Player IA — {PlayerOptions.Describe(ctx)}.");
        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            ctx.Log.Warn($"{missing}. Sem o piloto automático, ele só se defende (reflexos) e come da barra; os planos falham com o motivo.");
        }

        await FindPlayerAsync(ctx);
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (Hero.PlayerId is null)
        {
            if (ctx.Time.Every("procurarJogador", TimeSpan.FromSeconds(3)))
            {
                await FindPlayerAsync(ctx);
            }

            return;
        }

        if (ctx.Time.Every("estado", TimeSpan.FromSeconds(1)))
        {
            await GuardedAsync(ctx, "estado", () => Hero.RefreshAsync(ctx, ctx.CancellationToken));
        }

        if (ctx.Time.Every("hora", TimeSpan.FromSeconds(5)))
        {
            await GuardedAsync(ctx, "hora", () => Hero.CheckTimeAsync(ctx, ctx.CancellationToken));
        }

        if (!_greeted && Hero.Inventory is not null)
        {
            _greeted = true;
            Greet(ctx);
        }

        // O reflexo tem a vez: ele está agindo e o piloto ainda dirige → para o piloto (o passo espera e retoma).
        if (Autopilot.ClientBusy && ctx.Reflexes.IsActive(Hero.ReflexName) && ctx.Time.Every("ceder", TimeSpan.FromMilliseconds(500)))
        {
            ctx.Fire(() => Autopilot.YieldToReflexAsync(ctx), "o reflexo tem a vez");
        }

        try
        {
            PlayerGoals.AnswerQuestions(ctx);
            PlayerGoals.Cycle(ctx);
        }
        catch (InvalidOperationException ex) when (ctx.IsStopping)
        {
            ctx.Log.Debug($"parando: {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            // O laço autônomo não para por um erro de decisão: avisa (no máximo a cada 30 s) e tenta de novo no próximo ciclo.
            if (ctx.Time.Every("erro:utilidade", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"utilidade: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (ctx.Time.Every("progresso", TimeSpan.FromSeconds(30)) && PlayerMemory.SaveProgress(ctx) is { } progress)
        {
            ctx.Log.Info($"progresso: {progress}");
        }
    }

    public override Task OnStop(ScriptContext ctx)
    {
        if (_onPlan is not null)
        {
            ctx.Plans.Changed -= _onPlan;
            _onPlan = null;
        }

        return Task.CompletedTask;
    }

    // O "oi" de cada sessão (não a cada recarga): o progresso da última vez e o objetivo de agora.
    private static void Greet(ScriptContext ctx)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - ctx.State.Get(GreetedKey, 0L) < (long)TimeSpan.FromMinutes(10).TotalMilliseconds)
        {
            return;
        }

        ctx.State.Set(GreetedKey, now);
        var objective = PlayerOptions.ObjectiveLabel(PlayerOptions.Objective(ctx));
        var last = PlayerMemory.LastProgress(ctx);
        var lastObjective = PlayerMemory.LastObjective(ctx);
        var line = last is null
            ? $"Começando do zero. Objetivo: {objective}."
            : $"Voltei! Da última vez: {last}. Objetivo: {objective}"
              + (lastObjective is not null && lastObjective != PlayerOptions.Objective(ctx) ? $" (antes era {PlayerOptions.ObjectiveLabel(lastObjective)})." : ".");
        PlayerVoice.Say(ctx, line, important: true);
        var lessons = PlayerMemory.Lessons(ctx);
        if (lessons.Length > 0)
        {
            ctx.Log.Info($"lições que eu trago: {lessons}");
        }
    }

    private static async Task FindPlayerAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            Hero.WarnOnce(ctx, "semJogador", "sem player.query: o Player IA precisa saber quem é o jogador (no Minecraft: o lado servidor ou o relé).");
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            Hero.Observe(me);
            ctx.Log.Info($"jogador: {me.Describe()}");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("avisoJogador", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"ainda sem jogador no mundo ({ex.Message}).");
            }
        }
    }

    // Um passo do laço; um "não" do jogo vira aviso (uma vez, se for falta de permissão/capacidade), nunca erro.
    private static async Task GuardedAsync(ScriptContext ctx, string what, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (ModBridgeException ex) when (Hero.IsDegraded(ex))
        {
            Hero.WarnOnce(ctx, what + ":" + ex.GetType().Name, $"{what}: o jogo não deixa agora ({ex.Message}); sigo sem isso.");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("erro:" + what, TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"{what}: {ex.Message}");
            }
        }
    }
}
