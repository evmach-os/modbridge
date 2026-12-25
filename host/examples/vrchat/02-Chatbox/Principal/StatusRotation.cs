// StatusRotation — o "painel" do chatbox: a cada 8 s mostra uma informação diferente.
//
// Rodízio: relógio → tempo online → frase → relógio... Cada item é uma ação síncrona (Acoes/Sincronas/), que só
// monta o texto e chama Chatbox.Post. Quem envia de fato é este script, com Chatbox.Flush(ctx) a cada tick —
// assim o limite do VRChat (uma mensagem a cada 1,5 s) vale para tudo, inclusive para as ações disparadas pelo
// botão "Executar ação" do Studio.

public sealed class StatusRotation : ModScript
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(8);

    private static readonly string[] Items = ["mostrar-relogio", "mostrar-tempo-online", "proxima-frase"];

    public override Task OnStart(ScriptContext ctx)
    {
        // O início fica no estado: um hot reload não zera o "online há".
        var started = ctx.State.GetOrAdd("inicioMs", () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        StatusClock.MarkStart(started);

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Warn("a sessão não tem player.chat: as mensagens só aparecem no log.");
        }
        else
        {
            ctx.Log.Info($"chatbox ligado: um item a cada {Interval.TotalSeconds:0} s (no máximo 1 mensagem a cada {Chatbox.MinInterval.TotalSeconds:0.0} s).");
        }

        return Task.CompletedTask;
    }

    public override Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.Every("rodizio", Interval))
        {
            var next = ctx.State.Increment("rodizio") - 1;
            ctx.Actions.Run(Items[(int)(next % Items.Length)]);
        }

        Chatbox.Flush(ctx);
        return Task.CompletedTask;
    }

    public override Task OnStop(ScriptContext ctx)
    {
        ctx.Log.Info($"chatbox: {Chatbox.SentCount} mensagem(ns) enviada(s), {Chatbox.ReplacedCount} substituída(s) antes de sair.");
        return Task.CompletedTask;
    }
}
