// Dodge — ação assíncrona "esquivar": pulo + passo para trás e para o lado, depois encara quem bateu.
//
// POR QUE ASSÍNCRONA: a esquiva é uma sequência no tempo — pula, segura o movimento por 0,45 s, ESPERA, solta as
// teclas e só então vira para o atacante. Isso não cabe num tick (uma ação síncrona não pode esperar o jogo).
// POR QUE Concurrency = Skip: cada golpe recebido pede uma esquiva; enquanto uma está em andamento, as outras são
// ignoradas (empilhar esquivas faria o jogador "dançar" sem parar). O modo construtor cancela a esquiva em
// andamento (ctx.Actions.Cancel) — o finally solta as teclas mesmo assim.
// Quando há escudo na mão secundária (e as mãos estão livres), o OnHurt prefere "erguer-escudo" a esquivar. A esquiva
// não usa as mãos — só as pernas: enquanto ela roda, o Principal não manda passos de aproximação (as duas brigariam
// pelo movimento).
//
// O lado alterna a cada esquiva (direita, esquerda...), guardado no ctx.State. Argumento opcional "atacante" (ID).

[Action(Reflex.DodgeAction, Description = "Esquiva: pulo + passo para trás e para o lado; encara o atacante (argumento atacante = ID).", Concurrency = ActionConcurrency.Skip)]
public sealed class Dodge : IAsyncAction
{
    private static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(450);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerMovement))
        {
            Reflex.WarnOnce(ctx, "player.movement", "sem player.movement: sem esquiva.");
            return;
        }

        if (Reflex.BuilderMode)
        {
            return;
        }

        var attacker = args.Get("atacante", string.Empty);
        var dodges = ctx.State.Increment("esquivas");
        var side = dodges % 2 == 0 ? 1f : -1f; // strafe positivo = direita no Minecraft
        var player = ctx.Session.Player;
        try
        {
            if (caps.Has(CapabilityNames.PlayerJump))
            {
                await player.JumpAsync(ct: ct);
            }

            await player.SetMovementAsync(forward: -0.5f, strafe: side, duration: StepTime, ct: ct);
            await Task.Delay(StepTime, ct);
            ctx.Log.Info($"esquiva #{dodges} para a {(side > 0 ? "direita" : "esquerda")}.");

            if (!string.IsNullOrEmpty(attacker) && caps.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(attacker, ct: ct); // encara quem bateu
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"esquiva incompleta: {ex.Message}");
        }
        finally
        {
            await Reflex.ReleaseMovementAsync(ctx);
        }
    }
}
