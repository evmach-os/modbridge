// AvatarReactions — ação de evento "entity.parameters_changed": reage aos parâmetros do avatar.
//
// O evento traz em data["changed"] só os parâmetros que mudaram (nome → valor novo). Leia com:
//   e.TryGetChangedParameter<bool>("AFK", out var afk)   → mudou e é conversível para bool?
//   e.GetChangedParameter("MB_Acenar", false)            → valor novo, ou o padrão
//   e.ChangedParameters                                   → o mapa inteiro (nome → Value)
//
// Reações:
// - AFK ligou  → "Volto já!" no chatbox; AFK desligou → "Voltei!" (e quanto tempo ficou fora);
// - o toggle MB_Acenar mudou → emote (ligou = acenar, desligou = comemorar).
//
// O emote roda em segundo plano (ctx.Fire) para não segurar a fila de eventos durante os 3 s dele. Mudanças de
// VRCEmote (inclusive as que nós mesmos fazemos) são ignoradas, senão o script reagiria a si mesmo.

[OnEvent("entity.parameters_changed")]
public sealed class AvatarReactions : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var ct = ctx.CancellationToken;
        var changed = e.ChangedParameters;
        if (changed.Count == 0 || (changed.Count == 1 && changed.ContainsKey(Avatar.EmoteParameter)))
        {
            return;
        }

        ctx.Log.Debug($"parâmetros mudaram: {string.Join(", ", changed.Select(kv => $"{kv.Key}={kv.Value.Describe()}"))}");

        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk))
        {
            await OnAfkChangedAsync(ctx, afk, ct);
        }

        if (e.HasChangedParameter(Avatar.ToggleParameter))
        {
            var on = e.GetChangedParameter(Avatar.ToggleParameter, false);
            var emote = on ? Avatar.WaveEmote : Avatar.CheerEmote;
            var count = ctx.State.Increment("emotes");
            ctx.Log.Info($"{Avatar.ToggleParameter} = {on}: emote {emote} (nº {count}).");
            ctx.Fire(() => Avatar.PlayEmoteAsync(ctx, emote, Avatar.EmoteDuration, ct), "emote");
        }
    }

    private static async Task OnAfkChangedAsync(ScriptContext ctx, bool afk, CancellationToken ct)
    {
        // O VRChat pode repetir o valor (ex.: ao trocar de avatar): só reage quando muda de verdade.
        var wasAfk = ctx.State.Get("afk", false);
        if (afk == wasAfk)
        {
            return;
        }

        ctx.State.Set("afk", afk);
        if (afk)
        {
            ctx.State.Set("afkDesdeMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await Avatar.SayAsync(ctx, "Volto já! (AFK)", ct);
            return;
        }

        var since = ctx.State.Get("afkDesdeMs", 0L);
        var away = since > 0
            ? DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(since)
            : TimeSpan.Zero;
        var text = away >= TimeSpan.FromMinutes(1)
            ? $"Voltei! (fiquei {(int)away.TotalMinutes} min fora)"
            : "Voltei!";
        await Avatar.SayAsync(ctx, text, ct);
    }
}
