// FeelPain — ação de evento "entity.damaged": o protagonista sente o golpe.
//
// O evento chega para QUALQUER entidade atingida (capacidade events.entity): e.SourceId = quem foi atingido,
// e.TargetId = quem bateu (vazio em queda, fogo, afogamento...), data "amount" e "cause". Aqui só interessa o
// próprio jogador: o golpe vira um estímulo na mente (Compartilhado/Mind.cs), que no próximo "pensamento" fica em
// alerta — e trata quem bateu como ameaça, mesmo que não seja um mob hostil.

[OnEvent("entity.damaged")]
public sealed class FeelPain : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var playerId = Mind.PlayerId;
        if (playerId is null || e.SourceId != playerId)
        {
            return Task.CompletedTask;
        }

        var amount = e.GetDouble("amount") ?? 0;
        var cause = e.GetString("cause") ?? "desconhecida";
        var attacker = string.IsNullOrEmpty(e.TargetId) ? null : e.TargetId;
        Mind.RegisterDamage(attacker);

        var total = ctx.State.Increment("ferimentos");
        var from = attacker is null ? string.Empty : $", de {attacker}";
        ctx.Log.Info($"ai! {amount:0.#} de dano (causa: {cause}{from}); {total} ferimento(s) até agora.");
        return Task.CompletedTask;
    }
}
