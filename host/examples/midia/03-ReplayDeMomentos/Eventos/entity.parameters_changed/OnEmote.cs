// OnEmote — ação de evento "entity.parameters_changed" (protocolo 1.2): um emote do VRChat.
//
// data["changed"] é um mapa nome → valor com os parâmetros que mudaram. No VRChat, VRCEmote > 0 = um emote começou
// (0 = acabou). Em outros jogos o evento pode trazer outros parâmetros: aqui só o VRCEmote conta.

[OnEvent("entity.parameters_changed")]
public sealed class OnEmote : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var changed = e.Get("changed");
        if (changed is { KindCase: Value.KindOneofCase.MapValue }
            && changed.MapValue.Fields.TryGetValue("VRCEmote", out var emote)
            && emote.AsLong() is long n
            && n > 0)
        {
            Moments.Trigger(ctx, $"emote {n}");
        }

        return Task.CompletedTask;
    }
}
