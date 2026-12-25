// GoToPlace — ação assíncrona "ir-ate-lugar": o parceiro vai até um lugar marcado e espera lá.
//
// O lugar vem da MEMÓRIA DO MUNDO (fato "lugar:<nome>", gravado por "marcar-lugar" / "!marcar casa"): ele existe
// só no mundo em que foi marcado — em outro save, "casa" é outro lugar (ou nenhum).
//
// Dois passos, para não brigar com o cérebro (Principal/PartnerBrain.cs), que é quem manda no parceiro:
// 1. pedido de fora (chat "!ir casa", Studio "Executar ação" com lugar = casa): escolhe o modo "ir até" com esse
//    destino e termina. No próximo "pensamento", o cérebro entra no modo e roda esta ação de novo;
// 2. rodando pelo cérebro (o parceiro já está no modo "ir até"): manda andar (companion move_to), espera o jogo
//    avisar a chegada (companion.action_finished) e guarda a viagem como lembrança. Lá, ele fica esperando até o
//    dono trocar o modo (clique, "!seguir"...). O move_to do jogo é só a navegação comum (protocolo 1.8: não cava nem
//    constrói); se ele não chega, vai pelo caminho do HOST (ModBridge.Voxels, VoxelWorker.GoToAsync — um trabalho
//    "goto" do VoxelJobs, que cava e faz ponte se precisar).
// Uma ameaça no caminho interrompe (defender tem prioridade); depois da briga, o cérebro retoma a viagem.
//
// Concurrency = Replace: pedir outro lugar no meio do caminho cancela a viagem anterior.
// Argumento "lugar" (padrão "casa").

[Action(Partner.GoToAction, Description = "O parceiro vai até um lugar marcado neste mundo e espera lá (argumento lugar, padrão casa).", Concurrency = ActionConcurrency.Replace)]
public sealed class GoToPlace : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var name = PartnerMemory.CleanPlaceName(args.Get("lugar", "casa"));
        var place = name.Length == 0 ? null : PartnerMemory.FindPlace(ctx, name);
        if (place is null)
        {
            var known = PartnerMemory.PlaceNames(ctx);
            var hint = known.Count == 0 ? $"Marque com !marcar {name}." : $"Conheço: {string.Join(", ", known)}.";
            ctx.Log.Info($"lugar \"{name}\" não marcado neste mundo.");
            await PartnerTalk.SayAsync(ctx, id, $"Não conheço \"{name}\" neste mundo. {hint}", ct);
            if (Partner.ChosenMode == PartnerState.GoTo)
            {
                Partner.ChosenMode = PartnerState.Follow;
            }

            return;
        }

        if (Partner.Current != PartnerState.GoTo)
        {
            // Passo 1: escolhe o modo; o cérebro roda esta ação de novo quando entrar nele.
            Partner.Destination = name;
            Partner.ChosenMode = PartnerState.GoTo;
            ctx.Log.Info($"modo escolhido: ir até \"{name}\" {place}.");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "irSemControle", "sem companion.control: o parceiro não anda até os lugares.");
            return;
        }

        // Passo 2: a viagem.
        Partner.Destination = name;
        var withEvents = ctx.Session.Capabilities.Has(CapabilityNames.EventsCompanion);
        var companions = ctx.Session.Companions;
        try
        {
            var self = await companions.TryGetAsync(id, ct);
            var distance = self is null ? 0 : self.DistanceTo(place.ToVec3());
            if (double.IsFinite(distance) && distance < 2)
            {
                await PartnerTalk.SayAsync(ctx, id, $"Já tô em \"{name}\".", ct);
                return;
            }

            // Sem o aviso de chegada, espera o tempo de andar até lá (uns 3 m/s) com folga.
            var timeout = withEvents
                ? TimeSpan.FromSeconds(90)
                : TimeSpan.FromSeconds(Math.Clamp(double.IsFinite(distance) ? (distance / 3) + 5 : 20, 5, 90));

            using var move = Partner.Expect(id, "move_to");
            await companions.MoveToAsync(id, place.ToVec3(), speed: 1.2, ct: ct);
            await PartnerTalk.SayAsync(ctx, id, $"Tô indo pra \"{name}\".", ct);
            var arrived = await PartnerClock.WaitAsync(ctx, move, timeout, ct);
            if (withEvents && !arrived && ctx.Session.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig))
            {
                // O caminho comum não deu: o do host (cava e faz ponte).
                ctx.Log.Info($"o move_to não chegou em \"{name}\"; tentando pelo caminho do host.");
                var target = place.ToVec3();
                var run = await PartnerTasks.RunHostAsync(ctx, id, "goto", (w, c) => w.GoToAsync(target, 1.5, c), null, ct);
                arrived = run.Result is { Success: true };
            }

            if (withEvents && !arrived)
            {
                ctx.Log.Info($"o parceiro não conseguiu chegar em \"{name}\" (caminho bloqueado ou longe demais).");
                await PartnerTalk.SayAsync(ctx, id, $"Não achei o caminho até \"{name}\"...", ct);
                return;
            }

            var trips = ctx.State.Increment("viagens");
            PartnerMemory.Note(ctx, $"Fui até \"{name}\" a pedido de {Partner.OwnerName ?? "meu dono"}.", "viagem", 0.3, Partner.OwnerName);
            ctx.Log.Info($"o parceiro chegou em \"{name}\" ({trips}ª viagem nesta execução).");
            await PartnerTalk.SayAsync(ctx, id, $"Cheguei em \"{name}\". Vou te esperar aqui.", ct);
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "viagemRecusada", $"o jogo não deixou o parceiro andar ({ex.Message}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"viagem interrompida: {ex.Message}");
        }
    }
}
