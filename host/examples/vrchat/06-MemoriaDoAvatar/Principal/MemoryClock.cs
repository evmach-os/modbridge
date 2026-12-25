// MemoryClock — o relógio do assistente.
//
// OnStart: diz no log onde está cada memória (global e deste mundo), quanto ela já guarda e o que falta na sessão.
// A cada tick: envia o chatbox pendente (Chatbox.Flush: uma mensagem por vez, com o limite do VRChat).
// A cada 15 s: o pulso do diário (Diary.PulseAsync) — lê AFK e humor do jogador, soma o tempo jogado e marca "visto
//   agora" na memória (é esse sinal que diz, depois de um hot reload, que a sessão continua).

public sealed class MemoryClock : ModScript
{
    private static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(15);

    public override Task OnStart(ScriptContext ctx)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        ctx.Log.Info($"memória global \"{owner.Name}\": {owner.Facts.Count} fatos, {owner.EpisodeCount} lembranças; "
            + $"memória deste mundo (\"{world.World}\"): {world.Facts.Count} fatos, {world.EpisodeCount} lembranças.");

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Info("sem entity.parameters: sem histórico de emotes, humor (MB_Humor), MB_Marcar e MB_Lembrar.");
        }

        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            ctx.Log.Info("sem player.query: o AFK só chega pelo evento.");
        }

        if (!caps.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info("sem player.chat: as falas do assistente ficam só no log.");
        }

        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.Every("pulso", PulseInterval))
        {
            await Diary.PulseAsync(ctx);
        }

        Chatbox.Flush(ctx);
    }
}
