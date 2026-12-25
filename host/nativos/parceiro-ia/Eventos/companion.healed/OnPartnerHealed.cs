// OnPartnerHealed — ação de evento "companion.healed" (protocolo 1.6): o parceiro se curou comendo um minério.
//
// Minérios (e lingotes) curam o parceiro — carvão 10%, cobre 15%, redstone e lápis 20%, ferro 30%, ouro 50%, esmeralda
// 75%, diamante 100%, netherita 100% + resistência; blocos não contam. Dado pelo jogador (agachado + clique, ou jogado
// perto) e ele ferido: come na hora. Com a vida abaixo de 40% e sem combate imediato: come sozinho o MENOR item da
// mochila que resolva. Mais de um minério dado ao desligado o religa (Eventos/companion.rebooted).
// e.SourceId = o companheiro; data "item", "amount" (vida recuperada), "health" (vida depois) e "source" ("given" =
// dado pelo jogador; "backpack" = da mochila).
// Sempre no log e na memória (fato "curas"; o dado vira lembrança). FALAR, só às vezes: no máximo um comentário a cada
// 45 s (dado) ou 3 min (mochila), e nem sempre — cura é rotina, e ele não fala sem motivo. Desligado, quem fala é o
// "religuei".

[OnEvent("companion.healed")]
public sealed class OnPartnerHealed : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        var item = e.GetString("item");
        if (id is null || e.SourceId != id || string.IsNullOrEmpty(item))
        {
            return;
        }

        var given = e.GetString("source") == "given";
        var heals = PartnerMemory.Healed(ctx, item, given ? "given" : "backpack");
        var name = PartnerGear.ItemName(item);
        var health = e.GetDouble("health") is { } h ? $", vida {h:0.#}" : string.Empty;
        ctx.Log.Info($"{Partner.Name} se curou com {name} ({(given ? "dado pelo jogador" : "da mochila")}: +{(e.GetDouble("amount") ?? 0):0.#}{health}; {heals}ª cura neste mundo).");
        if (Partner.PoweredOff)
        {
            return;
        }

        var key = given ? "comentarCura" : "comentarCuraMochila";
        var every = given ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(3);
        if (!ctx.Time.Every(key, every) || Random.Shared.NextDouble() > (given ? 0.6 : 0.35))
        {
            return;
        }

        await PartnerTalk.SayAsync(ctx, id, PartnerTalk.HealLine(name, given), ctx.CancellationToken);
    }
}
