// WalkSquare — o avatar anda num quadrado e pula no fim de cada volta.
//
// No VRChat, o OSC não tem "olhe para tal direção": dá só para girar a câmera um tanto a partir de onde ela
// está. Por isso a capacidade player.look vem com params["convention"] = "relative-only", e o quadrado é feito
// com Player.TurnAsync(90) (giro relativo) — nunca com Player.LookAsync(yaw, pitch), que o VRChat recusa
// (INVALID_ARGUMENT). Em jogos com rotação absoluta (Minecraft, mock), TurnAsync funciona igual.
//
// Um passo a cada 2,5 s, sempre no OnTick: passos pares andam (SetMovementAsync com duração — o jogo solta
// sozinho no fim), passos ímpares giram 90°. Depois dos 4 lados, pula (player.jump). O passo atual fica no
// ctx.State: depois de um hot reload, o quadrado continua de onde parou.

public sealed class WalkSquare : ModScript
{
    private static readonly TimeSpan StepInterval = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan WalkTime = TimeSpan.FromSeconds(2);
    private const float TurnDegrees = 90f;
    private const int StepsPerLap = 8; // 4 lados × (andar + girar)

    public override Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerMovement))
        {
            ctx.Log.Warn("a sessão não tem player.movement: o avatar fica parado.");
            return Task.CompletedTask;
        }

        if (!caps.Has(CapabilityNames.PlayerLook))
        {
            ctx.Log.Info("sem player.look: o avatar só anda para a frente (sem virar).");
        }
        else if (IsRelativeOnly(ctx))
        {
            ctx.Log.Info("player.look só relativo (VRChat): o quadrado usa Player.TurnAsync, não LookAsync.");
        }

        if (!caps.Has(CapabilityNames.PlayerJump))
        {
            ctx.Log.Info("sem player.jump: sem pulo no fim da volta.");
        }

        ctx.Log.Info($"andando em quadrado: {WalkTime.TotalSeconds:0} s por lado, giros de {TurnDegrees:0}°.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement) || !ctx.Time.Every("passo", StepInterval))
        {
            return;
        }

        var step = (int)(ctx.State.Get("passo", 0L) % StepsPerLap);
        ctx.State.Set("passo", (long)((step + 1) % StepsPerLap));
        var ct = ctx.CancellationToken;

        try
        {
            if (step % 2 == 0)
            {
                // Anda por um tempo fixo: se o script parar no meio, o avatar para sozinho.
                await ctx.Session.Player.SetMovementAsync(forward: 1, duration: WalkTime, ct: ct);
                ctx.Log.Debug($"lado {(step / 2) + 1} de 4");
                return;
            }

            await TurnAsync(ctx, ct);
            if (step == StepsPerLap - 1)
            {
                await FinishLapAsync(ctx, ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o jogo recusou o passo {step + 1}: {ex.Message}");
        }
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.StopAsync(ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
    }

    private static async Task TurnAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook) || ctx.State.Get("semGiro", false))
        {
            return;
        }

        try
        {
            // Giro relativo: funciona no VRChat (relative-only) e em jogos com rotação absoluta.
            await ctx.Session.Player.TurnAsync(TurnDegrees, ct: ct);
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            // O jogo não aceita giro relativo: segue em linha reta (avisa uma vez só).
            ctx.State.Set("semGiro", true);
            ctx.Log.Warn($"o jogo não aceitou o giro relativo ({ex.Message}); seguindo sem virar.");
        }
    }

    private static async Task FinishLapAsync(ScriptContext ctx, CancellationToken ct)
    {
        var laps = ctx.State.Increment("voltas");
        ctx.Log.Info($"volta nº {laps} completa.");
        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerJump))
        {
            await ctx.Session.Player.JumpAsync(ct: ct);
        }
    }

    private static bool IsRelativeOnly(ScriptContext ctx) =>
        string.Equals(
            ctx.Session.Capabilities.GetParam(CapabilityNames.PlayerLook, "convention")?.AsString(),
            "relative-only",
            StringComparison.OrdinalIgnoreCase);
}
