// DigStaircase — ação assíncrona "cavar-escada": o parceiro cava uma escada para baixo (protocolo 1.8, capacidade
// companion.dig) — "cava uma escada", "!escada 20".
//
// Quem decide é o HOST (ModBridge.Voxels, VoxelWorker.StaircaseAsync): o padrão 1x2 com degraus (dá para voltar
// subindo), na direção para onde ele está virado, até a profundidade pedida (no máximo 48 blocos); para na água/lava, em
// bloco que o jogo recusa ou sem ferramenta. O fim é o resultado do trabalho do host (PartnerTasks.RunHostAsync): blocos
// quebrados e quanto desceu (pela altura antes e depois). A memória guarda de onde a escada começa.
// Não é retomada sozinha se for interrompida (recomeçar de outro lugar faria outra escada).
// Concurrency = Skip. É uma TAREFA (Partner.Errands). Argumentos: "profundidade" (1 a 48, padrão 16) e "avisar"
// (padrão sim).

[Action(Partner.StairsAction, Description = "O parceiro cava uma escada para baixo, em degraus (argumento profundidade, 1 a 48, padrão 16).", Concurrency = ActionConcurrency.Skip)]
public sealed class DigStaircase : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: \"cavar escada\" fica para depois.");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionDig))
        {
            Partner.WarnOnce(ctx, "semEscada", "sem companion.dig (protocolo 1.8): o parceiro não cava escadas. Atualize o ModBridge no jogo.");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei cavar escadas (precisa do ModBridge novo no jogo).", ct);
            return;
        }

        var depth = Math.Clamp(args.Get("profundidade", 16), 1, 48);
        var spoken = $"cavar uma escada de {depth} blocos";
        Partner.BeginTask(spoken);
        PartnerTasks.BeginNarration(quiet: false);
        try
        {
            var start = await PartnerTasks.PositionAsync(ctx, id, ct);
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, $"Vou cavar uma escada pra baixo ({PartnerTalk.Blocks(depth)}).", ct);
            }

            var run = await PartnerTasks.RunHostAsync(ctx, id, "staircase", (w, c) => w.StaircaseAsync(null, depth, 1, null, c), null, ct);
            if (run.Refused is { } refused)
            {
                if (!Partner.PoweredOff)
                {
                    ctx.Log.Info($"o jogo recusou cavar a escada: {refused}");
                    await PartnerTalk.SayAsync(ctx, id, $"Não consigo cavar aqui ({refused}).", ct);
                }

                return;
            }

            if (run.Result is not { } dug)
            {
                return;
            }

            var result = await PartnerTasks.WithDescentAsync(ctx, id, dug, start, ct);

            PartnerMemory.DugStairs(ctx, result, start, Partner.OwnerName);
            ctx.Log.Info($"escada: {(result.Success ? "ok" : $"parou ({result.Reason})")} — desceu {result.Depth}, quebrou {result.Dug}.");
            await PartnerGear.RefreshAsync(ctx, id, ct);
            if (result.Reason != "shutdown")
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerTasks.StairsLine(result), ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"{spoken}\" interrompida: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info($"o jogo demorou a responder durante \"{spoken}\" (tempo esgotado).");
        }
        finally
        {
            Partner.EndTask(spoken);
            Partner.RequestFollow();
        }
    }
}
