// UsefulChore — ação assíncrona "tarefa-util": a tarefa útil que o parceiro com IA escolheu SOZINHO (autonomia —
// Compartilhado/PartnerChores.cs). Quem roda: a ferramenta fazer_tarefa do cérebro de IA (Cerebros/PartnerMind.cs) ou,
// sem o motor, a escolha padrão.
//
// 1. AVISA antes, numa frase curta (o "aviso" da IA, ou o padrão da tarefa) — em "recolher", só quando acha algo (sem
//    nada no chão, ele não fala nada);
// 2. faz a tarefa pelas MESMAS ações dos pedidos do dono:
//    - recolher → "coletar-entregar" até não achar mais (no máximo 8 itens);
//    - madeira / pedra → "obter" (8 troncos / 16 pedras, a até 32 m do dono, narrando só o importante);
//    - tochas → "fabricar" 8 tochas (gravetos e tábuas ele faz sozinho, se tiver troncos);
//    - vigiar → colado no dono (2 a 5 m), olhando em volta, por até 2 min ou até amanhecer.
// Uma ORDEM do dono cancela na hora (Partner.OwnerOrdered → Cancel): o cancelamento passa para a ação de dentro, que
// manda o jogo parar. Ele não guarda lembrança de cada tarefa útil (só o resultado de "obter", que já é lembrado).
// No modo AUTÔNOMO, o argumento "meta" diz que o objetivo é o de Compartilhado/PartnerAutonomy.cs, que faz o trabalho aqui
// dentro: assim toda ordem do dono o cancela pelo mesmo caminho.
// Concurrency = Skip. É uma TAREFA (Partner.Errands). Argumentos: "tarefa" (a chave) e "aviso" (a frase; vazio = a
// padrão).

[Action(Partner.ChoreAction, Description = "Tarefa útil escolhida sozinho, perto do dono (argumentos: tarefa = recolher|madeira|pedra|tochas|vigiar, aviso).", Concurrency = ActionConcurrency.Skip)]
public sealed class UsefulChore : IAsyncAction
{
    private const int MaxCollected = 8;

    private static readonly TimeSpan WatchFor = TimeSpan.FromMinutes(2);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            return;
        }

        if (args.Get("meta", string.Empty).Length > 0)
        {
            try
            {
                await PartnerAutonomy.CarryOutAsync(ctx, id, args.Get("retomando", false), ct); // o modo autônomo escolheu
            }
            finally
            {
                Partner.RequestFollow();
            }

            return;
        }

        if (PartnerChores.Find(args.Get("tarefa", string.Empty)) is not { } chore)
        {
            ctx.Log.Info($"tarefa útil desconhecida: \"{args.Get("tarefa", string.Empty)}\".");
            return;
        }

        var announcement = PartnerVoice.Clean(args.Get("aviso", string.Empty), chore.Announcement);
        ctx.Log.Info($"tarefa útil (por conta própria): {chore.Key} — {chore.Description}.");
        try
        {
            switch (chore.Key)
            {
                case "recolher":
                    await CollectAsync(ctx, id, announcement, ct);
                    break;

                case "madeira" or "pedra":
                    await PartnerTalk.SayAsync(ctx, id, announcement, ct);
                    await ctx.Actions.RunAsync(
                        Partner.ObtainAction,
                        ActionArgs.Of(
                            ("alvo", chore.Key),
                            ("quantidade", chore.Key == "madeira" ? 8 : 16),
                            ("raio", PartnerChores.ChoreRadius),
                            ("extras", false),
                            ("avisar", false),
                            ("autonoma", true)),
                        ct);
                    break;

                case "tochas":
                    await PartnerTalk.SayAsync(ctx, id, announcement, ct);
                    await ctx.Actions.RunAsync(Partner.CraftAction, ActionArgs.Of(("item", "tocha"), ("quantidade", 8), ("avisar", false)), ct);
                    break;

                case "vigiar":
                    await PartnerTalk.SayAsync(ctx, id, announcement, ct);
                    await WatchAsync(ctx, id, ct);
                    break;
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"tarefa útil \"{chore.Key}\" interrompida: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug($"o jogo demorou a responder na tarefa útil \"{chore.Key}\".");
        }
        finally
        {
            Partner.RequestFollow();
        }
    }

    // Recolher: coleta (pega e entrega ao dono) até não achar mais; avisa só quando acha o primeiro.
    private static async Task CollectAsync(ScriptContext ctx, string id, string announcement, CancellationToken ct)
    {
        var collected = 0;
        while (collected < MaxCollected)
        {
            await ctx.Actions.RunAsync(Partner.CollectAction, ActionArgs.Empty, ct);
            if (!CollectAndDeliver.LastDelivered)
            {
                break;
            }

            if (collected++ == 0)
            {
                await PartnerTalk.SayAsync(ctx, id, announcement, ct);
            }
        }

        ctx.Log.Info(collected == 0 ? "tarefa útil \"recolher\": nada no chão por perto." : $"tarefa útil \"recolher\": {collected} itens entregues.");
    }

    // Vigiar: colado no dono, olhando em volta, até amanhecer ou passar o tempo (o reflexo e a defesa cuidam das brigas).
    internal static async Task WatchAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        var companions = ctx.Session.Companions;
        var until = DateTimeOffset.UtcNow + WatchFor;
        var step = 0;
        while (DateTimeOffset.UtcNow < until && Partner.IsNight && !Partner.PoweredOff)
        {
            if (!Partner.ReflexHolds(ctx))
            {
                if (step % 3 == 0)
                {
                    await companions.FollowAsync(id, minDistance: 2, maxDistance: 16, speed: 1.1, ct: ct);
                }
                else if (Partner.OwnerPosition is { } owner)
                {
                    // Olha para um ponto em volta do dono (8 m, girando).
                    var angle = step * 1.3;
                    await companions.LookAtAsync(id, new Vec3(owner.X + (8 * Math.Cos(angle)), owner.Y + 1, owner.Z + (8 * Math.Sin(angle))), ct);
                }
            }

            step++;
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }
}
