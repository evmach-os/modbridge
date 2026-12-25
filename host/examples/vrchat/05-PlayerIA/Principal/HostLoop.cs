// HostLoop — o "relógio" do Player IA: percebe, decide e fala, sem esperar ordens.
//
// OnStart: lê o objetivo e os pesos (opções), registra as habilidades e condições dos planos, retoma o cansaço
//   (ctx.State sobrevive ao hot reload), diz no log o que funciona nesta sessão e manda a IA interpretar o objetivo.
// A cada tick: envia o chatbox pendente (Chatbox.Flush: uma mensagem por vez, com os limites do VRChat).
// A cada 1 s: a percepção do avatar e dos jogadores (player.query — Avatar.PollAsync).
// A cada 2 s: o Director decide (utilidade → plano; histerese; empates; planos que terminaram; quem saiu).
// A cada 2 intervalos da visão: se for útil (sozinho, procurando gente; ou numa conversa, conferindo se a pessoa ainda
//   está ali), um olhar em segundo plano (Vision.LookAsync respeita o intervalo; explorar e dar espaço olham sozinhos).
// OnStop: solta o movimento. O plano em andamento é cancelado pelo host (Parar do Studio).

public sealed class HostLoop : ModScript
{
    private static readonly TimeSpan SenseInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DecideInterval = TimeSpan.FromSeconds(2);

    public override Task OnStart(ScriptContext ctx)
    {
        var settings = Settings.Load(ctx);
        Skills.Register(ctx);
        Director.Begin(ctx);

        ctx.Log.Info($"Player IA (anfitrião social) começando sozinho — {Settings.Describe()} Para parar: botão Parar do Studio.");
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerMovement))
        {
            ctx.Log.Info("sem player.movement: ele não anda (explorar e dar espaço ficam só no giro e na espera).");
        }

        if (!caps.Has(CapabilityNames.PlayerLook))
        {
            ctx.Log.Info("sem player.look: ele não vira.");
        }

        if (!caps.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info("sem player.chat: as falas ficam só no log.");
        }

        if (!caps.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Info("sem entity.parameters: sem gestos/emotes e sem os parâmetros do avatar pelo evento.");
        }

        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            ctx.Log.Info("sem player.query: sem AFK/velocidade pela sondagem (só pelo evento) e sem a lista de jogadores.");
        }

        if (!settings.UseVision)
        {
            ctx.Log.Info("visão desligada (opção usarVisao): ele anda às cegas e só sabe de gente pela conversa e pelo Studio.");
        }
        else if (!caps.Has(CapabilityNames.MediaScreen))
        {
            ctx.Log.Info("sem media.screen (bridge sem captura de tela, ex.: --no-media): sem visão — anda às cegas.");
        }
        else
        {
            ctx.Log.Info($"visão ligada: um print a cada {settings.VisionInterval.TotalSeconds:0} s no máximo, só quando é útil.");
        }

        ctx.Fire(() => Settings.InterpretObjectiveAsync(ctx, ctx.CancellationToken), "interpretar o objetivo");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        Chatbox.Flush(ctx);

        if (ctx.Time.Every("sentir", SenseInterval))
        {
            await Avatar.PollAsync(ctx);
        }

        if (ctx.Time.Every("decidir", DecideInterval))
        {
            Director.Tick(ctx);
        }

        var now = DateTimeOffset.UtcNow;
        if (Vision.Enabled(ctx)
            && ctx.Time.Every("olhar", Settings.Current.VisionInterval * 2)
            && Director.WantsToLook(now))
        {
            ctx.Fire(() => Vision.LookAsync(ctx, "procurar gente / conferir a conversa", false, ctx.CancellationToken), "visão");
        }
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        await Body.StopAsync(ctx);
    }
}
