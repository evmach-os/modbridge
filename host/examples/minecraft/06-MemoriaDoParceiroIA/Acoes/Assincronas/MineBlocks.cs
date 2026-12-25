// MineBlocks — ação assíncrona "minerar": o parceiro JUNTA blocos como um jogador e recolhe o que cair (protocolo 1.8:
// a decisão é do HOST — ModBridge.Voxels; o jogo só quebra um bloco e anda pelos pontos; capacidade companion.dig).
//
// 1. traduz o alvo (PartnerGear.MineTargetFor → a palavra do vocabulário do host): "ferro", "carvão", "pedra" (= pedra
//    e pedregulho, nada de diorito/andesito), "madeira", "minério", "qualquer"... (ou um ID/tag direto);
// 2. começa um TRABALHO DO HOST (VoxelJobs.Start, "gather": VoxelWorker.GatherAsync) e espera o resultado (o
//    Task<WorkResult>): primeiro o que está À VISTA (o mais perto, seguindo o veio); sem nada à vista, cava PROCURANDO —
//    túnel 3x3 para a frente, ou escada para baixo se na frente só tem terra. Falta a ferramenta: o host tenta fazer;
// 3. o que entrou no inventário (lido antes e depois) vira o resultado (MineResult: blocos, itens, motivo), guardado
//    na MEMÓRIA do mundo (PartnerMemory.Mined) e falado: "Pronto! Minerei 3 blocos de minério de ferro: ferro bruto x3.";
// 4. relê o inventário (a picareta gastou durabilidade, a mochila encheu).
//
// Concurrency = Skip: um "!minerar" no meio de outro é ignorado (o chat avisa). Minerar é uma TAREFA (Partner.Errands):
// o cérebro não manda seguir nem coletar enquanto ela roda; uma ameaça (defender) ou um clique de troca de modo cancelam
// a ação — e o trabalho do host para junto (o token), com o que já foi minerado contando do mesmo jeito.
// Argumentos: "alvo" (padrão "minério"), "quantidade" (1 a 64, padrão 1), "raio" (m de busca à vista; 0 = 16) e
// "avisar" (padrão true; false = não anuncia o começo — a IA já falou).

[Action(Partner.MineAction, Description = "O parceiro junta blocos: o que está à vista primeiro, senão cava procurando (túnel 3x3 ou escada) (argumentos: alvo = ferro|carvão|pedra|madeira|minério|..., quantidade, raio).", Concurrency = ActionConcurrency.Skip)]
public sealed class MineBlocks : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null)
        {
            ctx.Log.Info("o parceiro ainda não chegou.");
            return;
        }

        var requested = args.Get("alvo", "minério").Trim();
        if (PartnerGear.MineTargetFor(requested) is not { } target || PartnerGear.SpecFor(ctx, target.Target) is not { } spec)
        {
            ctx.Log.Info($"alvo de mineração desconhecido: \"{requested}\".");
            await PartnerTalk.SayAsync(ctx, id, $"Não sei minerar \"{requested}\". Tente: {PartnerGear.MineAliases}.", ct);
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionDig, CapabilityNames.WorldBlocks))
        {
            Partner.WarnOnce(ctx, "semCavar", "sem companion.dig/world.blocks: o parceiro não minera (protocolo 1.8; num servidor, falta a permissão \"companion.dig\").");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não consigo minerar.", ct);
            return;
        }

        var count = Math.Clamp(args.Get("quantidade", 1), 1, 64);
        var radius = Math.Clamp(args.Get("raio", 0.0), 0, 16);
        var owner = Partner.OwnerName;
        var options = new GatherOptions { Radius = radius > 0 ? (int)Math.Round(radius) : 16 };

        try
        {
            ctx.Log.Info($"o parceiro foi minerar {count}× {target.Label} ({spec.Key}{(radius > 0 ? $", raio {radius:0} m" : string.Empty)}).");
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, count == 1 ? $"Vou minerar {target.Label}!" : $"Vou minerar {count} de {target.Label}!", ct);
            }

            var before = await PartnerGear.RefreshAsync(ctx, id, ct);
            var work = await VoxelJobs.Start(ctx.Session, id, "gather", (w, c) => w.GatherAsync(spec, count, options, c), ct);
            ct.ThrowIfCancellationRequested(); // cancelada (ordem nova, defender): o trabalho do host já parou o corpo
            var after = await PartnerGear.RefreshAsync(ctx, id, ct);
            var result = MineResult.FromWork(work, PartnerGear.Gained(before, after));
            var total = PartnerMemory.Mined(ctx, target.Label, result, owner);
            var mined = ctx.State.Increment("blocosMinerados", result.Mined);
            ctx.Log.Info($"mineração de {target.Label}: {(result.Success ? "ok" : $"falhou ({result.Reason}: {work.Message})")}, "
                         + $"{result.Mined} blocos [{PartnerGear.ListItems(result.Items)}] ({mined} nesta execução, {total} neste mundo).");
            if (result.Success && result.Mined > 0)
            {
                await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(1.5), ct);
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
}
