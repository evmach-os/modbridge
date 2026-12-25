// RaiseShield — ação assíncrona "erguer-escudo": vira para a ameaça e segura o escudo da mão secundária por um tempo.
//
// POR QUE ASSÍNCRONA: erguer o escudo é SEGURAR o botão de usar (~1,2 s), e durante esse tempo as mãos estão
// ocupadas: a ação vira para a ameaça (o escudo só protege pela frente; o await volta quando a mira chega), ergue o
// escudo e ESPERA ele baixar para só então devolver as mãos. Uma ação síncrona não teria como "segurar".
// POR QUE Concurrency = Skip: o Principal vê o esqueleto puxando o arco a cada 0,25 s e pede o escudo de novo; com
// um escudo já erguido, esses pedidos são ignorados — o próximo só depois de baixar (e, se ele ainda estiver
// mirando, sobe de novo).
// Quem pede: o Principal (atirador mirando de longe, ninguém a 4 m) e o OnHurt (levei um golpe e tenho escudo → em vez
// de esquivar). Entre um golpe e outro da espada, quem ergue o escudo é a própria ação "atacar".
//
// Argumentos: "alvo" (ID de quem encarar; opcional) e "segurarMs" (padrão 1200). Precisa do escudo na mão secundária
// (player.inventory) e de player.use_item.

[Action(Reflex.ShieldAction, Description = "Ergue o escudo da mão secundária virado para o alvo (argumentos alvo = ID, segurarMs).", Concurrency = ActionConcurrency.Skip)]
public sealed class RaiseShield : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!Reflex.CanBlock(ctx))
        {
            ctx.Log.Debug("sem escudo na mão secundária (ou sem player.inventory/player.use_item): não ergo escudo.");
            return;
        }

        if (Reflex.BuilderMode)
        {
            return;
        }

        var hold = TimeSpan.FromMilliseconds(Math.Clamp(args.Get("segurarMs", Reflex.ShieldHold.TotalMilliseconds), 200, 5000));
        var threat = args.Get("alvo", string.Empty);
        using var hands = await Reflex.TakeHandsAsync(Reflex.ShieldAction, hold + TimeSpan.FromMilliseconds(500), ct);
        if (hands is null)
        {
            ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): escudo fica para depois.");
            return;
        }

        var player = ctx.Session.Player;
        try
        {
            if (!string.IsNullOrEmpty(threat) && ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(threat, duration: Reflex.ShieldAim, ct: ct); // o escudo só protege pela frente
            }

            await player.UseItemAsync("off", hold, ct: ct);
            var blocks = ctx.State.Increment("escudos");
            var from = string.IsNullOrEmpty(threat) ? string.Empty : $" contra {threat}";
            ctx.Log.Info($"escudo erguido #{blocks}{from} por {hold.TotalSeconds:0.#} s.");
            await Task.Delay(hold, ct); // as mãos continuam ocupadas enquanto o escudo está erguido
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para erguer o escudo: {ex.Message}");
        }
    }
}
