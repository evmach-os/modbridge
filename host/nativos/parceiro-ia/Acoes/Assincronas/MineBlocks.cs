// MineBlocks — ação assíncrona "minerar": o parceiro JUNTA blocos como um jogador (protocolo 1.8, decidido pelo HOST:
// ModBridge.Voxels, VoxelWorker.GatherAsync; capacidade companion.dig).
//
// 1. traduz o alvo (PartnerGear.MineTargetFor → a palavra do vocabulário do host): "ferro", "carvão", "pedra" (= pedra
//    e pedregulho, nada de diorito/andesito), "madeira", "minério", "qualquer"... (ou um ID/tag direto);
// 2. começa um TRABALHO DO HOST (PartnerTasks.RunHostAsync → VoxelJobs, "gather") e espera o fim: primeiro o que está À
//    VISTA (o mais perto, seguindo o veio); sem nada à vista, cava PROCURANDO — túnel 3x3 para a frente, ou escada para
//    baixo se na frente só tem terra. Falta a ferramenta: o host faz (mesa, gravetos, picareta) uma vez;
// 3. o que entrou no inventário vira o resultado (MineResult: blocos, itens, motivo), guardado na MEMÓRIA do mundo
//    (PartnerMemory.Mined) e falado: "Pronto! Minerei 3 blocos de minério de ferro: ferro bruto x3.";
// 4. relê o inventário (a picareta gastou durabilidade, a mochila encheu);
// 5. NADA ACHADO: se ele estava perto de onde lembrava ter achado o alvo, a lembrança perde peso (lugares mudam).
// "procurarEmVolta" = não: só o que está à vista (sem cavar procurando).
//
// Concurrency = Skip: um "!minerar" no meio de outro é ignorado (o chat avisa). Minerar é uma TAREFA (Partner.Errands):
// o cérebro não manda seguir nem coletar enquanto ela roda; uma ameaça (defender), o reflexo ou um clique de troca de
// modo param o trabalho do host — reason "interrupted", e o que já foi minerado conta do mesmo jeito.
// Argumentos: "alvo" (padrão "minério"), "quantidade" (1 a 64, padrão 1), "raio" (m de busca à vista, perto primeiro; 0 = 64),
// "avisar" (padrão true; false = não anuncia o começo — a IA já falou) e "procurarEmVolta" (padrão true).

[Action(Partner.MineAction, Description = "O parceiro junta blocos como um jogador: o que está à vista primeiro, senão cava procurando (túnel 3x3 ou escada) (argumentos: alvo = ferro|carvão|pedra|madeira|minério|..., quantidade, raio).", Concurrency = ActionConcurrency.Skip)]
public sealed class MineBlocks : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var requested = args.Get("alvo", "minério").Trim();
        if (PartnerGear.MineTargetFor(requested) is not { } target || PartnerTasks.SpecFor(ctx, target.Target) is not { } spec)
        {
            ctx.Log.Info($"alvo de mineração desconhecido: \"{requested}\".");
            await PartnerTalk.SayAsync(ctx, id, $"Não sei minerar \"{requested}\". Tenta: {PartnerGear.MineAliases}.", ct);
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionDig))
        {
            Partner.WarnOnce(ctx, "semCavar", "sem companion.dig: o parceiro não minera (protocolo 1.8; num servidor, falta a permissão \"companion.dig\").");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não consigo minerar.", ct);
            return;
        }

        var count = Math.Clamp(args.Get("quantidade", 1), 1, 64);
        var radius = Math.Clamp(args.Get("raio", 0.0), 0, 64);
        var searchAround = args.Get("procurarEmVolta", true);
        var owner = Partner.OwnerName;
        var options = new GatherOptions
        {
            Pattern = searchAround ? DigPattern.Auto : DigPattern.Visible,
            Radius = radius > 0 ? (int)Math.Round(radius) : 64,
        };

        try
        {
            ctx.Log.Info($"o parceiro foi minerar {count}× {target.Label} ({spec.Key}{(radius > 0 ? $", raio {radius:0} m" : string.Empty)}).");
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, count == 1 ? $"Vou minerar {target.Label}." : $"Vou minerar {count} de {target.Label}.", ct);
            }

            PartnerTasks.BeginNarration(quiet: false);
            var run = await PartnerTasks.RunHostAsync(ctx, id, "gather", (w, c) => w.GatherAsync(spec, count, options, c), spec, ct);
            if (run.Refused is { } refused || run.Result is not { } done)
            {
                ctx.Log.Info($"o jogo recusou minerar \"{spec.Key}\": {run.Refused}");
                await PartnerTalk.SayAsync(ctx, id, $"Não consigo minerar {target.Label} ({run.Refused}).", ct);
                return;
            }

            var result = MineResult.FromTask(done, visibleOnly: !searchAround);
            var total = PartnerMemory.Mined(ctx, target.Label, result, owner);
            var mined = ctx.State.Increment("blocosMinerados", result.Mined);
            ctx.Log.Info($"mineração de {target.Label}: {(result.Success ? "ok" : $"falhou ({result.Reason}{(done.Message is null ? string.Empty : $": {done.Message}")})")}, "
                         + $"{result.Mined} blocos [{PartnerGear.ListItems(result.Items)}] ({mined} nesta execução, {total} neste mundo).");
            await PartnerGear.RefreshAsync(ctx, id, ct);
            if (result.Success && result.Mined > 0)
            {
                await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(1.5), ct);
            }

            if (result.Reason is "no_block_in_radius" or "nothing_found")
            {
                await ForgetStaleFindAsync(ctx, id, requested, radius, ct);
            }

            await PartnerTalk.SayAsync(ctx, id, PartnerTalk.MineLine(result, target.Label), ct);
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "mineracaoRecusada", $"o jogo não deixou o parceiro minerar ({ex.Message}). Num servidor: falta a permissão \"companion.dig\".");
            await PartnerTalk.SayAsync(ctx, id, "O jogo não me deixa minerar aqui.", ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"mineração interrompida: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info("o jogo demorou a responder durante a mineração (tempo esgotado).");
        }
        finally
        {
            // Minerar substitui o "seguir": o Principal manda seguir de novo.
            Partner.RequestFollow();
        }
    }

    /// <summary>
    /// Nada achado: se ele está perto de onde LEMBRAVA ter achado este alvo (fato "achados"), a lembrança perde peso — na
    /// segunda vez, é esquecida (lugares mudam). Sem a posição dele, nada muda.
    /// </summary>
    private static async Task ForgetStaleFindAsync(ScriptContext ctx, string id, string requested, double radius, CancellationToken ct)
    {
        if (PartnerTasks.ObtainTargetFor(requested)?.Label is not { } label)
        {
            return;
        }

        var here = await PartnerTasks.PositionAsync(ctx, id, ct);
        if (here is not null && PartnerMemory.MissedNear(ctx, label, here, radius > 0 ? radius : 64, "minerei ali perto e não achei") is { } changed)
        {
            ctx.Log.Info($"lugares mudam — {changed}.");
        }
    }
}
