// AvatarAssistant — o relógio do assistente.
//
// A cada tick: envia o chatbox pendente (Chatbox.Flush, com o limite do VRChat).
// A cada 1 s: lê o jogador (player.query) — velocidade acima de 0,2 m/s conta como atividade; AFK/Seated também são
//   lidos daqui (de parameters ou extra), para o caso de o evento não chegar — e reavalia o modo (ativo → ocioso).
// Ocioso há um tempo: um emote de vez em quando (dançar, depois acenar...), a cada 40 s.
// A cada 60 s, se ativo ou ocioso: roda "observar-ambiente" (só faz algo com media.screen).

public sealed class AvatarAssistant : ModScript
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleEmoteInterval = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan LookInterval = TimeSpan.FromSeconds(60);
    private const double MovingSpeed = 0.2;

    private static readonly int[] IdleEmotes = [Reactions.DanceEmote, Reactions.WaveEmote, Reactions.ClapEmote];

    public override Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        ctx.Log.Info($"assistente {Assistant.Describe(Assistant.Mode)}; fica ocioso após {Assistant.IdleAfter.TotalSeconds:0} s sem atividade.");
        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            ctx.Log.Info("sem player.query: a atividade vem só dos parâmetros do avatar.");
        }

        if (!caps.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Info("sem entity.parameters: sem emotes, sem AFK/Seated pelo evento e sem o toggle MB_Assistente.");
        }

        if (!caps.Has(CapabilityNames.MediaScreen))
        {
            ctx.Log.Info("sem media.screen: o assistente não comenta a iluminação.");
        }

        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.Every("sondar", PollInterval))
        {
            await PollPlayerAsync(ctx);
            Reactions.Apply(ctx, Assistant.Tick());
        }

        IdleEmotesTick(ctx);

        var mode = Assistant.Mode;
        if (mode is AssistantMode.Active or AssistantMode.Idle
            && ctx.Session.Capabilities.Has(CapabilityNames.MediaScreen)
            && ctx.Time.Every("observar", LookInterval))
        {
            ctx.Actions.Run("observar-ambiente");
        }

        Chatbox.Flush(ctx);
    }

    private static async Task PollPlayerAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        EntityState me;
        try
        {
            me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para ler o jogador: {ex.Message}");
            return;
        }

        var speed = me.Velocity?.Length ?? 0;
        if (speed > MovingSpeed)
        {
            Reactions.Apply(ctx, Assistant.ReportActivity("movimento"));
        }

        // No VRChat, AFK e Seated são só de leitura: podem vir em parameters ou em extra.
        if (ReadFlag(me, Assistant.AfkParameter) is bool afk)
        {
            Reactions.Apply(ctx, Assistant.SetAfk(afk));
        }

        if (ReadFlag(me, Assistant.SeatedParameter) is bool seated)
        {
            Reactions.Apply(ctx, Assistant.SetSeated(seated));
        }
    }

    private static bool? ReadFlag(EntityState entity, string name)
    {
        if (entity.TryGetParameter<bool>(name, out var value))
        {
            return value;
        }

        return entity.Extra.TryGetValue(name, out var raw) ? raw.AsBool() : null;
    }

    private static void IdleEmotesTick(ScriptContext ctx)
    {
        var nextAt = ctx.State.Get("proximoEmoteOciosoMs", 0L);
        if (Assistant.Mode != AssistantMode.Idle)
        {
            if (nextAt != 0)
            {
                ctx.State.Set("proximoEmoteOciosoMs", 0L);
            }

            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (nextAt == 0)
        {
            // Acabou de ficar ocioso: o primeiro emote sai depois de um intervalo inteiro.
            ctx.State.Set("proximoEmoteOciosoMs", now + (long)IdleEmoteInterval.TotalMilliseconds);
            return;
        }

        if (now < nextAt)
        {
            return;
        }

        var count = ctx.State.Increment("emotesOciosos");
        Reactions.Emote(ctx, IdleEmotes[(int)((count - 1) % IdleEmotes.Length)], seconds: 4);
        ctx.State.Set("proximoEmoteOciosoMs", now + (long)IdleEmoteInterval.TotalMilliseconds);
    }
}
