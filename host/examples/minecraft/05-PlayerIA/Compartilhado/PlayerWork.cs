// PlayerWork — o TRABALHO por trás das habilidades: andar, minerar, obter, fabricar, fundir, colocar, comer, caçar,
// procurar, cavar escada e túnel — tudo montado sobre o piloto automático (Compartilhado/Autopilot.cs).
//
// - ANDAR (GoToAsync): o HOST calcula o caminho (ModBridge.Voxels: VoxelPathfinder; pode cavar e construir), o cliente
//   anda; um trecho que precisa cavar ou pôr bloco vai pelo VoxelWorker do host; a cada trecho de 40 pontos — ou quando
//   trava ("stuck") — calcula o caminho de novo (o mundo muda no meio: mobs, blocos, água).
// - MINERAR um bloco (MineAtAsync): chega a menos de 4 m e segura o ataque (o cliente escolhe a ferramenta da barra).
// - OBTER (ObtainAsync), a cadeia completa de um recurso:
//     1. já tem o bastante? pronto; falta a picareta do degrau? faz (EnsurePickaxeAsync: junta madeira/pedra/ferro,
//        funde e fabrica, colocando a bancada quando precisa);
//     2. vai aonde já achou (memória "achado:<alvo>"), se for perto;
//     3. scan em ANÉIS de 16, 32, 48 e 64 m: o que achar, minera (o mais perto primeiro);
//     4. nada? vai ao melhor lugar que o scan viu (ravina, caverna, paredão) e procura lá;
//     5. recurso de superfície (madeira, pedra, carvão, terra...) ainda sem achar? EXPEDIÇÃO (ExpeditionAsync): ele é o
//        próprio jogador, não tem dono para ficar perto — sai numa direção ainda não explorada (para onde já achou o
//        alvo, se lembra; senão longe da trilha das expedições, dos lugares lembrados e das regiões onde não tinha), anda
//        em trechos de ~56 m (o caminho do host vai em etapas de 48 m e a procura até 64 m: encadeia
//        trechos) com um scan a cada parada, minera o que achar e lembra a trilha, os lugares novos e onde não tinha.
//        Para no teto (opção "expedicaoMax", padrão 1000 m; 0 = sem teto), no prazo do passo, à noite, com fome ou
//        ferido — e a utilidade pode trocar de plano no meio (segurança, fome, noite). Comida (caçar) e "procurar" usam a
//        mesma expedição;
//     6. minério de subsolo (ferro, diamante...) ainda sem achar? ESCADA para baixo até a camada certa e TÚNEIS curtos
//        (2 de altura), procurando a cada trecho.
//   "obter ferro 3" = ficar com PELO MENOS 3 (o que já tem conta): assim as receitas podem repetir passos sem desperdício.
// - FABRICAR (CraftItemAsync): receita 3x3 → garante uma mesa de trabalho a até 4 blocos (fabrica uma se não tiver e
//   COLOCA do lado; no fim, recolhe); faltou ingrediente básico (tábuas, gravetos) → faz antes; faltou material bruto
//   (madeira, pedra, ferro) → obtém.
// - FUNDIR (SmeltAsync): garante combustível (carvão ou madeira) e uma fornalha perto (fabrica e coloca), e funde.
// - ESCADA (StaircaseAsync): degraus 1x3 na direção em que olha — quebra os 3 blocos do próximo degrau, põe um bloco de
//   chão se houver buraco embaixo e desce; para com vida baixa, lava/água ou bloco protegido.
// Todas devolvem SkillResult/TaskOutcome com o motivo em pt-BR (vai para o histórico do plano e para o nível 4) e
// informam o andamento (ISkillContext.Report) para o plano não ficar "parado".

public static class PlayerWork
{
    /// <summary>Alcance para minerar/colocar (m, dos olhos ao centro do bloco).</summary>
    public const double Reach = 4.2;

    /// <summary>Os anéis do scan do "obter" (m) — o "por perto"; além disso, a expedição.</summary>
    public static readonly double[] Rings = [16, 32, 48, 64];

    /// <summary>O alcance do scan do mod (m; o servidor não procura além disto).</summary>
    public const double ScanReach = 64;

    /// <summary>Cada trecho da expedição (m): o caminho do mod vai até 128 m — um trecho bem dentro disso.</summary>
    public const double ExpeditionLeg = 56;

    /// <summary>Um trecho que andou menos que isto = travado (água, penhasco, sem caminho): vira.</summary>
    private const double StuckLeg = 8;

    /// <summary>Folga antes do prazo do passo: a expedição para antes, com o motivo (o passo não morre por prazo).</summary>
    private static readonly TimeSpan DeadlineMargin = TimeSpan.FromSeconds(45);

    /// <summary>Viradas quando um trecho trava, a partir da direção que vinha (graus).</summary>
    private static readonly double[] Detours = [60, -60, 120, -120, 180];

    private static readonly HashSet<string> Edible = new(StringComparer.Ordinal) { "cow", "pig", "chicken", "sheep", "rabbit", "mooshroom", "goat" };

    // ------------------------------------------------------------------ posições

    /// <summary>A célula (bloco) de uma posição: pés de um jogador em (x, 64.0, z) → célula y 64.</summary>
    public static (int X, int Y, int Z) Cell(Vec3 p) => ((int)Math.Floor(p.X), (int)Math.Floor(p.Y + 0.001), (int)Math.Floor(p.Z));

    /// <summary>A posição de um bloco (coordenadas inteiras).</summary>
    public static Vec3 BlockAt(int x, int y, int z) => new(x, y, z);

    /// <summary>Onde ficar de pé numa célula (o centro, na altura dos pés).</summary>
    public static Vec3 StandAt(int x, int y, int z) => new(x + 0.5, y, z + 0.5);

    /// <summary>O centro de um bloco.</summary>
    public static Vec3 Center(Vec3 block) => new(block.X + 0.5, block.Y + 0.5, block.Z + 0.5);

    /// <summary>A direção cardeal para onde olha (graus do Minecraft: a frente é (−sen yaw, cos yaw)).</summary>
    public static (int Dx, int Dz) Facing(double yaw)
    {
        var radians = yaw * Math.PI / 180;
        var fx = -Math.Sin(radians);
        var fz = Math.Cos(radians);
        return Math.Abs(fx) >= Math.Abs(fz) ? (fx >= 0 ? 1 : -1, 0) : (0, fz >= 0 ? 1 : -1);
    }

    /// <summary>Dados de um resultado (para o histórico do plano).</summary>
    public static IReadOnlyDictionary<string, object?> Data(params (string Key, object? Value)[] items) =>
        items.ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);

    // ------------------------------------------------------------------ andar

    /// <summary>Vai até <paramref name="target"/> (chegar a <paramref name="arrive"/> m), recalculando o caminho a cada trecho.</summary>
    public static async Task<TaskOutcome> GoToAsync(ISkillContext s, Vec3 target, double arrive, string label, CancellationToken ct, bool dig = true, bool build = true)
    {
        var ctx = s.Ctx;
        var first = double.NaN;
        var failures = 0;
        for (var round = 0; round < 16 && failures < 4; round++)
        {
            var here = await Hero.PositionAsync(ctx, ct);
            if (here is null)
            {
                return TaskOutcome.Fail("não sei onde estou (sem player.query)");
            }

            var left = here.DistanceTo(target);
            if (double.IsNaN(first))
            {
                first = Math.Max(left, 0.1);
            }

            if (left <= arrive + 0.75)
            {
                return TaskOutcome.Ok();
            }

            s.Report($"indo até {label}: faltam {left:0} m", Math.Clamp(1 - (left / first), 0, 1));
            PathPlan path;
            try
            {
                path = await Autopilot.PathAsync(ctx, target, arrive, build, dig, ct);
            }
            catch (ModBridgeException ex) when (!Hero.IsDegraded(ex))
            {
                failures++;
                s.Report($"sem caminho agora ({ex.Message}); tentando de novo");
                await Task.Delay(800, ct);
                continue;
            }

            if (path.NeedsWork)
            {
                // Precisa cavar ou fazer ponte: esse trecho vai pelo VoxelWorker do host (o corpo do jogador).
                var worked = await Autopilot.WorkPathAsync(ctx, target, arrive, build, dig, ct);
                if (worked.Degraded)
                {
                    return worked;
                }

                if (!worked.Success)
                {
                    failures++;
                    s.Report($"caminho cavando travou ({worked.Reason ?? "?"}); recalculando");
                }

                continue;
            }

            if (!path.Reachable || path.Points.Count == 0)
            {
                if (++failures >= 2)
                {
                    return TaskOutcome.Fail($"não há caminho até {label}");
                }

                await Task.Delay(500, ct);
                continue;
            }

            var leg = path.Points.Take(Autopilot.LegPoints).ToList();
            var lastLeg = leg.Count == path.Points.Count;
            var sprint = left > 24 && !Hero.HurtWithin(TimeSpan.FromSeconds(5)) && Hero.FoodPoints > 6;
            var walked = await Autopilot.WalkAsync(ctx, leg, lastLeg ? arrive : 1.0, sprint, ct);
            if (walked.Interrupted)
            {
                await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
                continue; // o reflexo lutou no meio: de onde ficou, caminho novo
            }

            if (walked.Degraded)
            {
                return walked;
            }

            if (!walked.Success)
            {
                failures++;
                s.Report($"caminho travado ({walked.Reason ?? "?"}); recalculando");
            }
        }

        var end = await Hero.PositionAsync(ctx, ct);
        return end is not null && end.DistanceTo(target) <= arrive + 1.5 ? TaskOutcome.Ok() : TaskOutcome.Fail($"não consegui chegar até {label}");
    }

    // ------------------------------------------------------------------ minerar

    /// <summary>Chega perto do bloco e quebra (pega o que cair). O combate no meio = tenta de novo depois da calma.</summary>
    public static async Task<TaskOutcome> MineAtAsync(ISkillContext s, Vec3 block, string label, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var here = await Hero.PositionAsync(ctx, ct);
        if (here is null)
        {
            return TaskOutcome.Fail("não sei onde estou (sem player.query)");
        }

        if (here.With(y: here.Y + 1.6).DistanceTo(Center(block)) > Reach)
        {
            var went = await GoToAsync(s, Center(block), Reach - 1.6, label, ct);
            if (!went.Success)
            {
                return went;
            }
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var mined = await Autopilot.MineBlockAsync(ctx, block, collect: true, ct);
            if (!mined.Interrupted)
            {
                return mined;
            }

            await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
        }

        return TaskOutcome.Fail("o combate interrompeu a mineração três vezes");
    }

    /// <summary>Minera os blocos achados (o mais perto primeiro) até ter <paramref name="goal"/>. Devolve quanto tem e onde achou.</summary>
    public static async Task<(int Have, string? Reason, Vec3? Where)> MineHitsAsync(
        ISkillContext s, ObtainTarget target, IReadOnlyList<ScanHit> hits, int goal, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var have = PlayerItems.Count(Hero.Inventory, target.CountKey);
        var here = Hero.Position ?? hits[0].Position;
        var queue = hits.OrderBy(h => h.Position.DistanceTo(here)).Take(Math.Max(6, (goal - have) * 3)).ToList();
        string? reason = null;
        Vec3? where = null;
        var misses = 0;
        foreach (var hit in queue)
        {
            if (have >= goal)
            {
                break;
            }

            s.Report($"minerando {target.Label}: {have}/{goal}", goal > 0 ? Math.Clamp((double)have / goal, 0, 1) : null);
            var mined = await MineAtAsync(s, hit.Position, target.Label, ct);
            if (mined.Degraded)
            {
                return (have, mined.Reason, where);
            }

            if (!mined.Success)
            {
                reason = mined.Reason;
                if (mined.ReasonHas("missing_tool") || ++misses >= 4)
                {
                    break;
                }

                continue;
            }

            where ??= hit.Position;
            have = PlayerItems.Count(await Hero.RefreshInventoryAsync(ctx, ct), target.CountKey);
        }

        return (have, reason, where);
    }

    /// <summary>Procura em volta (raio <paramref name="radius"/>) e minera o que achar. Devolve quanto tem.</summary>
    public static async Task<int> MineAroundAsync(ISkillContext s, ObtainTarget target, double radius, int goal, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var scan = await Autopilot.ScanAsync(ctx, target.Scan, radius, sites: false, ct);
        if (scan.Blocks.Count == 0)
        {
            return PlayerItems.Count(Hero.Inventory, target.CountKey);
        }

        var (have, _, where) = await MineHitsAsync(s, target, scan.Blocks, goal, ct);
        if (where is not null)
        {
            PlayerMemory.Found(ctx, target.Key, target.Label, where);
        }

        return have;
    }

    // ------------------------------------------------------------------ obter (a cadeia completa)

    /// <summary>Fica com pelo menos <paramref name="want"/> de <paramref name="alvo"/> (veja o topo do arquivo).</summary>
    public static async Task<SkillResult> ObtainAsync(ISkillContext s, string alvo, int want, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var deadline = StepDeadline(s);
        var target = PlayerItems.ObtainTargetFor(alvo);
        if (target is null)
        {
            return SkillResult.Fail($"não sei obter \"{alvo}\" (ex.: madeira, pedra, carvão, ferro, diamante, terra, comida)");
        }

        if (target.Key == "comida")
        {
            return await HuntAsync(s, want, ct);
        }

        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        var have = PlayerItems.Count(inv, target.CountKey);
        if (have >= want)
        {
            return SkillResult.Ok($"já tenho {have} de {target.Label}", Data(("tem", have)));
        }

        if (PlayerItems.PickaxeTier(inv) < target.Tier)
        {
            var tool = await EnsurePickaxeAsync(s, target.Tier, ct);
            if (!tool.Success)
            {
                return SkillResult.Fail($"preciso de {PlayerItems.TierLabel(target.Tier)} para {target.Label}: {tool.Reason}");
            }
        }

        // 2. Onde já achei (se for perto).
        var here = await Hero.PositionAsync(ctx, ct);
        if (here is null)
        {
            return SkillResult.Fail("não sei onde estou (sem player.query)");
        }

        if (PlayerMemory.FoundNear(ctx, target.Key, here, 96) is { } spot)
        {
            s.Report($"indo aonde já achei {target.Label}");
            var went = await GoToAsync(s, spot, 3, $"o lugar do {target.Label}", ct);
            if (went.Success)
            {
                var before = have;
                have = await MineAroundAsync(s, target, 16, want, ct);
                if (have >= want)
                {
                    return Done(target, have);
                }

                if (have == before)
                {
                    PlayerMemory.ForgetFound(ctx, target.Key); // lugares mudam: lá não tem mais
                }
            }
        }

        // 3. Anéis.
        var sites = new List<ScanSite>();
        foreach (var ring in Rings)
        {
            s.Report($"procurando {target.Label} até {ring:0} m", Math.Clamp((double)have / want, 0, 1));
            var scan = await Autopilot.ScanAsync(ctx, target.Scan, ring, sites: true, ct);
            sites.AddRange(scan.Sites);
            if (scan.Blocks.Count == 0)
            {
                continue;
            }

            var (now, _, where) = await MineHitsAsync(s, target, scan.Blocks, want, ct);
            have = now;
            if (where is not null)
            {
                PlayerMemory.Found(ctx, target.Key, target.Label, where);
            }

            if (have >= want)
            {
                return Done(target, have);
            }
        }

        // 4. O melhor lugar que o scan viu (ravina, caverna, paredão).
        foreach (var site in BestSites(sites).Take(2))
        {
            var label = PlaceWord(site.Kind);
            s.Report($"indo a {label} ({site.Distance:0} m)");
            var went = await GoToAsync(s, site.Position, 3, label, ct);
            if (!went.Success)
            {
                continue;
            }

            have = await MineAroundAsync(s, target, 24, want, ct);
            if (have >= want)
            {
                return Done(target, have);
            }
        }

        // 5. Não tem por perto (madeira no deserto...): EXPEDIÇÃO até achar (minério de subsolo vai pela escada).
        Expedition? trip = null;
        if (!target.Underground && have < want)
        {
            (have, trip) = await MineFarAsync(s, target, want, PlayerOptions.ExpeditionLimit(ctx), deadline, ct);
            if (have >= want)
            {
                return Done(target, have);
            }
        }

        // 6. Subsolo: escada até a camada e túneis curtos.
        if (target.Underground && target.BestY is { } bestY)
        {
            for (var round = 0; round < 8 && have < want; round++)
            {
                here = await Hero.PositionAsync(ctx, ct);
                if (here is null)
                {
                    break;
                }

                var y = (int)Math.Floor(here.Y);
                var moved = y > bestY + 4
                    ? await StaircaseAsync(s, Math.Max(bestY, y - 24), 24, ct)
                    : await TunnelAsync(s, 8, ct);
                have = await MineAroundAsync(s, target, 16, want, ct);
                if (!moved.Success)
                {
                    s.Report($"parei de cavar: {moved.Reason}");
                    break;
                }
            }
        }

        have = PlayerItems.Count(await Hero.RefreshInventoryAsync(ctx, ct), target.CountKey);
        var far = trip is null ? string.Empty : $"; expedição: {trip.Reason ?? $"andei {trip.Walked:0} m"}";
        return have >= want
            ? Done(target, have)
            : SkillResult.Fail(have > 0
                ? $"só consegui {have} de {want} de {target.Label} (não achei mais{(trip is null ? " por perto" : string.Empty)}{far})"
                : $"não achei {target.Label} (procurei até {ScanReach:0} m{(target.Underground ? " e cavei para baixo" : string.Empty)}{far})",
                Data(("tem", have), ("andou", Math.Round(trip?.Walked ?? 0))));
    }

    private static SkillResult Done(ObtainTarget target, int have) =>
        SkillResult.Ok($"tenho {have} de {target.Label}", Data(("tem", have)));

    // Ravina e caverna primeiro (minério à vista nas paredes), o visível antes, o mais perto antes.
    private static IEnumerable<ScanSite> BestSites(IEnumerable<ScanSite> sites) =>
        sites.GroupBy(x => (Math.Round(x.Position.X / 8), Math.Round(x.Position.Z / 8))).Select(g => g.First())
             .OrderByDescending(x => x.Visible)
             .ThenBy(x => x.Kind switch { SiteKinds.Ravine => 0, SiteKinds.Cave => 1, SiteKinds.Mountain => 2, _ => 3 })
             .ThenBy(x => x.Distance);

    private static string PlaceWord(string kind) => kind switch
    {
        SiteKinds.Cave => "a caverna",
        SiteKinds.Ravine => "a ravina",
        SiteKinds.Mountain => "o paredão",
        _ => "o lugar",
    };

    // ------------------------------------------------------------------ caçar (obter comida)

    /// <summary>Caça animais por perto (vaca, porco, galinha, ovelha, coelho) até ter <paramref name="want"/> de comida.</summary>
    public static async Task<SkillResult> HuntAsync(ISkillContext s, int want, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerAttack) || !caps.Has(CapabilityNames.NpcQuery))
        {
            return SkillResult.Fail("sem player.attack/npc.query: não consigo caçar");
        }

        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var deadline = StepDeadline(s);
        var travelled = false;
        var have = PlayerItems.Count(await Hero.RefreshInventoryAsync(ctx, ct), "comida");
        for (var hunt = 0; hunt < want + 3 && have < want; hunt++)
        {
            var here = await Hero.PositionAsync(ctx, ct);
            if (here is null)
            {
                break;
            }

            var animals = await EdibleNearAsync(ctx, here, ct);
            if (animals.Count == 0)
            {
                if (hunt == 0 && !travelled)
                {
                    // Nenhum animal por perto: expedição até achar (comida é essencial).
                    travelled = true;
                    var trip = await ExpeditionAsync(s, "comida", "animais para caçar",
                        async token => Hero.Position is { } at && (await EdibleNearAsync(ctx, at, token)).Count > 0,
                        PlayerOptions.ExpeditionLimit(ctx), deadline, ct);
                    if (trip.Found)
                    {
                        hunt--;
                        continue;
                    }

                    return SkillResult.Fail($"nenhum animal (vaca, porco, galinha, ovelha) por perto para caçar; expedição: {trip.Reason ?? $"andei {trip.Walked:0} m"}");
                }

                if (hunt == 0)
                {
                    return SkillResult.Fail("nenhum animal (vaca, porco, galinha, ovelha) por perto para caçar");
                }

                break;
            }

            var prey = animals[0];
            var name = MobKinds.ShortName(prey.Type);
            s.Report($"caçando: {name} a {prey.DistanceTo(here):0} m");
            for (var strike = 0; strike < 14; strike++)
            {
                var now = await ctx.Session.Npcs.TryGetAsync(prey.Id, ct);
                if (now is not { Alive: true } || now.Position is null)
                {
                    break;
                }

                var me = await Hero.PositionAsync(ctx, ct);
                if (me is not null && me.DistanceTo(now.Position) > 3)
                {
                    var went = await GoToAsync(s, now.Position, 2, name, ct);
                    if (!went.Success)
                    {
                        break;
                    }

                    continue;
                }

                await Hero.WaitReflexCalmAsync(ctx, ct);
                await ctx.Session.Player.LookAtEntityAsync(prey.Id, duration: TimeSpan.FromMilliseconds(100), ct: ct);
                await ctx.Session.Player.AttackAsync(prey.Id, ct: ct);
                await Task.Delay(700, ct); // recarga do golpe
            }

            await Autopilot.CollectAsync(ctx, 5, ct);
            have = PlayerItems.Count(await Hero.RefreshInventoryAsync(ctx, ct), "comida");
        }

        return have >= want
            ? SkillResult.Ok($"tenho {have} de comida", Data(("tem", have)))
            : have > 0 ? SkillResult.Ok($"consegui {have} de comida (queria {want})", Data(("tem", have)))
            : SkillResult.Fail("não consegui caçar nada");
    }

    // Os animais de comer a até 48 m, o mais perto primeiro.
    private static async Task<List<EntityState>> EdibleNearAsync(ScriptContext ctx, Vec3 here, CancellationToken ct) =>
        (await ctx.Session.Npcs.ListAsync(near: here, radius: 48, ct: ct))
            .Where(n => n.Alive && Edible.Contains(MobKinds.ShortName(n.Type)))
            .OrderBy(n => n.DistanceTo(here))
            .ToList();

    // ------------------------------------------------------------------ ferramentas

    /// <summary>Garante uma picareta do degrau <paramref name="tier"/> (ou melhor): junta o material, funde e fabrica.</summary>
    public static async Task<SkillResult> EnsurePickaxeAsync(ISkillContext s, int tier, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        for (var t = Math.Max(1, PlayerItems.PickaxeTier(inv) + 1); t <= tier; t++)
        {
            s.Report($"preciso de {PlayerItems.TierLabel(t)}");
            var material = t switch
            {
                1 => PlayerItems.Count(inv, "madeira") < 3 && PlayerItems.Count(inv, "tabuas") < 9 ? await ObtainAsync(s, "madeira", 3, ct) : null,
                2 => PlayerItems.Count(inv, "pedra") < 3 ? await ObtainAsync(s, "pedra", 3, ct) : null,
                3 => await EnsureIngotsAsync(s, 3, ct),
                _ => SkillResult.Fail($"não sei fazer {PlayerItems.TierLabel(t)} sozinho"),
            };
            if (material is { Success: false })
            {
                return material;
            }

            inv = await Hero.RefreshInventoryAsync(ctx, ct);
            if (t >= 2 && PlayerItems.Count(inv, "graveto") < 2 && PlayerItems.Count(inv, "tabuas") < 2 && PlayerItems.Count(inv, "madeira") < 1)
            {
                var wood = await ObtainAsync(s, "madeira", 1, ct); // para os gravetos
                if (!wood.Success)
                {
                    return wood;
                }
            }

            var made = await CraftItemAsync(s, PlayerItems.TierItem(t), 1, 0, recoverTable: true, ct);
            if (!made.Success)
            {
                return made;
            }

            inv = Hero.Inventory;
        }

        return SkillResult.Ok($"tenho {PlayerItems.TierLabel(PlayerItems.PickaxeTier(Hero.Inventory))}");
    }

    // Lingotes de ferro: obtém o ferro bruto que faltar e funde.
    private static async Task<SkillResult> EnsureIngotsAsync(ISkillContext s, int count, CancellationToken ct)
    {
        var inv = await Hero.RefreshInventoryAsync(s.Ctx, ct);
        var ingots = PlayerItems.Count(inv, "lingote_ferro");
        if (ingots >= count)
        {
            return SkillResult.Ok($"tenho {ingots} lingotes de ferro");
        }

        var need = count - ingots;
        if (PlayerItems.Count(inv, "ferro_bruto") < need)
        {
            var iron = await ObtainAsync(s, "ferro", count, ct); // conta bruto + lingote
            if (!iron.Success)
            {
                return iron;
            }
        }

        return await SmeltAsync(s, "minecraft:raw_iron", need, ct);
    }

    // ------------------------------------------------------------------ fabricar

    /// <summary>
    /// Fabrica <paramref name="count"/> de <paramref name="id"/>: mesa de trabalho perto se for 3x3 (fabrica e coloca;
    /// <paramref name="recoverTable"/> = recolhe no fim), ingredientes básicos antes, material bruto obtido.
    /// </summary>
    public static async Task<SkillResult> CraftItemAsync(ISkillContext s, string id, int count, int depth, bool recoverTable, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: false, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var (result, placed) = await CraftCoreAsync(s, id, Math.Max(1, count), depth, ct);
        if (placed is { } table && recoverTable && Autopilot.CanDrive(ctx))
        {
            s.Report("recolhendo a mesa de trabalho");
            var back = await MineAtAsync(s, table, "a mesa de trabalho", ct);
            if (back.Success)
            {
                PlayerMemory.ForgetPlace(ctx, "mesa");
            }
        }

        return result;
    }

    private static async Task<(SkillResult Result, Vec3? Placed)> CraftCoreAsync(ISkillContext s, string id, int count, int depth, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var label = PlayerItems.Label(id);
        Vec3? placed = null;
        var tableReady = false;
        if (PlayerItems.Needs3x3(id))
        {
            var table = await EnsureTableAsync(s, depth, ct);
            if (!table.Success)
            {
                return (SkillResult.Fail(table.Reason ?? "sem mesa de trabalho"), null);
            }

            placed = table.Placed;
            tableReady = true;
        }

        for (var attempt = 0; attempt < 4; attempt++)
        {
            s.Report($"fabricando {label}{(count > 1 ? $" x{count}" : string.Empty)}");
            var made = await Autopilot.CraftAsync(ctx, id, count, ct);
            if (made.Success)
            {
                await Hero.RefreshInventoryAsync(ctx, ct);
                var what = made.Made.Count > 0 ? PlayerItems.Describe(made.Made) : $"{label}{(count > 1 ? $" x{count}" : string.Empty)}";
                return (SkillResult.Ok($"fiz {what}", Data(("feito", what))), placed);
            }

            if (made.NeedsTable && !tableReady)
            {
                var table = await EnsureTableAsync(s, depth, ct);
                if (!table.Success)
                {
                    return (SkillResult.Fail(table.Reason ?? "sem mesa de trabalho"), placed);
                }

                placed ??= table.Placed;
                tableReady = true;
                continue;
            }

            if (made.Missing.Count == 0 || depth >= 3)
            {
                return (SkillResult.Fail($"não deu para fazer {label}: {made.Reason ?? "o jogo recusou"}"), placed);
            }

            var inv = Hero.Inventory;
            foreach (var lack in made.Missing)
            {
                var step = await SupplyAsync(s, lack, inv, depth, ct);
                if (!step.Success)
                {
                    return (SkillResult.Fail($"falta {PlayerItems.Describe(made.Missing)} para {label}: {step.Reason}"), placed);
                }

                inv = Hero.Inventory;
            }
        }

        return (SkillResult.Fail($"não consegui fazer {label}"), placed);
    }

    // Um ingrediente que faltou: básico (tábuas, gravetos, mesa) = fabrica; lingote = funde; bruto = obtém.
    private static async Task<SkillResult> SupplyAsync(ISkillContext s, ItemAmount lack, InventoryState? inv, int depth, CancellationToken ct)
    {
        if (PlayerItems.BasicIngredient(lack.Id, inv) is { } basic)
        {
            if (PlayerItems.PathOf(basic).EndsWith("_planks", StringComparison.Ordinal) && PlayerItems.Count(inv, "madeira") == 0)
            {
                var wood = await ObtainAsync(s, "madeira", Math.Max(1, (lack.Count + 3) / 4), ct);
                if (!wood.Success)
                {
                    return wood;
                }
            }

            return await CraftItemAsync(s, basic, lack.Count, depth + 1, recoverTable: false, ct);
        }

        var path = PlayerItems.PathOf(lack.Id);
        if (path == "iron_ingot")
        {
            return await EnsureIngotsAsync(s, PlayerItems.Count(inv, "lingote_ferro") + lack.Count, ct);
        }

        var raw = path switch
        {
            "cobblestone" or "cobbled_deepslate" or "stone" => "pedra",
            "coal" or "charcoal" => "carvao",
            "diamond" => "diamante",
            "raw_iron" => "ferro",
            _ when path.EndsWith("_log", StringComparison.Ordinal) => "madeira",
            _ => null,
        };
        return raw is null
            ? SkillResult.Fail($"não sei conseguir {PlayerItems.Label(lack.Id)} sozinho")
            : await ObtainAsync(s, raw, PlayerItems.Count(inv, raw) + lack.Count, ct);
    }

    /// <summary>Uma mesa de trabalho a até 4 blocos: a lembrada, ou fabrica (se não carregar) e coloca do lado.</summary>
    public static async Task<(bool Success, Vec3? Placed, string? Reason)> EnsureTableAsync(ISkillContext s, int depth, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var here = await Hero.PositionAsync(ctx, ct);
        if (here is null)
        {
            return (false, null, "não sei onde estou");
        }

        if (PlayerMemory.Place(ctx, "mesa") is { } known && known.DistanceTo(here) <= 4)
        {
            return (true, null, null);
        }

        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        if (!PlayerItems.Has(inv, "mesa"))
        {
            var made = await CraftItemAsync(s, "minecraft:crafting_table", 1, depth + 1, recoverTable: false, ct);
            if (!made.Success)
            {
                return (false, null, $"sem mesa de trabalho ({made.Reason})");
            }
        }

        s.Report("colocando a mesa de trabalho");
        var placed = await PlaceNearAsync(ctx, "minecraft:crafting_table", ct);
        if (placed is null)
        {
            return (false, null, "não achei onde pôr a mesa de trabalho");
        }

        PlayerMemory.MarkPlace(ctx, "mesa", placed);
        return (true, placed, null);
    }

    // ------------------------------------------------------------------ fundir

    /// <summary>Funde <paramref name="count"/> de <paramref name="inputId"/>: combustível e fornalha perto (fabrica e coloca).</summary>
    public static async Task<SkillResult> SmeltAsync(ISkillContext s, string inputId, int count, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var label = PlayerItems.Label(inputId);
        var output = PlayerItems.SmeltOutputFor(inputId);
        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        var have = PlayerItems.Count(inv, inputId);
        if (have < count)
        {
            return SkillResult.Fail(have == 0 ? $"não tenho {label} para fundir" : $"só tenho {have} de {label} para fundir (queria {count})");
        }

        var fuel = (PlayerItems.Count(inv, "carvao") * 8) + ((PlayerItems.Count(inv, "madeira") + PlayerItems.Count(inv, "tabuas")) * 1.5);
        if (fuel < count)
        {
            s.Report("juntando combustível (madeira)");
            var wood = await ObtainAsync(s, "madeira", PlayerItems.Count(inv, "madeira") + (int)Math.Ceiling((count - fuel) / 1.5) + 1, ct);
            if (!wood.Success)
            {
                return SkillResult.Fail($"falta combustível: {wood.Reason}");
            }
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var furnace = await EnsureFurnaceAsync(s, ct);
            if (!furnace.Success)
            {
                return SkillResult.Fail(furnace.Reason ?? "sem fornalha");
            }

            CraftOutcome smelted;
            using (KeepReporting(s, $"fundindo {count} {label}"))
            {
                smelted = await Autopilot.SmeltAsync(ctx, inputId, count, ct);
            }

            if (smelted.Success)
            {
                await Hero.RefreshInventoryAsync(ctx, ct);
                var what = smelted.Made.Count > 0 ? PlayerItems.Describe(smelted.Made) : output is null ? label : PlayerItems.Label(output);
                return SkillResult.Ok($"fundi: {what}", Data(("feito", what)));
            }

            if (smelted.NeedsFuel)
            {
                return SkillResult.Fail("falta combustível (carvão ou madeira) na mochila");
            }

            if (!smelted.NeedsFurnace)
            {
                return SkillResult.Fail($"não deu para fundir {label}: {smelted.Reason}");
            }

            PlayerMemory.ForgetPlace(ctx, "fornalha"); // a lembrada não está mais lá (ou longe): outra
        }

        return SkillResult.Fail("não achei uma fornalha que funcionasse");
    }

    private static async Task<(bool Success, string? Reason)> EnsureFurnaceAsync(ISkillContext s, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var here = await Hero.PositionAsync(ctx, ct);
        if (here is null)
        {
            return (false, "não sei onde estou");
        }

        if (PlayerMemory.Place(ctx, "fornalha") is { } known && known.DistanceTo(here) <= 4)
        {
            return (true, null);
        }

        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        if (!PlayerItems.Has(inv, "fornalha"))
        {
            var made = await CraftItemAsync(s, "minecraft:furnace", 1, 0, recoverTable: true, ct);
            if (!made.Success)
            {
                return (false, $"sem fornalha ({made.Reason})");
            }
        }

        s.Report("colocando a fornalha");
        var placed = await PlaceNearAsync(ctx, "minecraft:furnace", ct);
        if (placed is null)
        {
            return (false, "não achei onde pôr a fornalha");
        }

        PlayerMemory.MarkPlace(ctx, "fornalha", placed);
        return (true, null);
    }

    // ------------------------------------------------------------------ colocar

    /// <summary>Coloca <paramref name="blockId"/> numa célula livre do lado (frente, direita, esquerda, trás). Nulo = não deu.</summary>
    public static async Task<Vec3?> PlaceNearAsync(ScriptContext ctx, string blockId, CancellationToken ct)
    {
        var me = await Hero.ReadSelfAsync(ctx, ct);
        if (me?.Position is null)
        {
            return null;
        }

        var (x, y, z) = Cell(me.Position);
        var (dx, dz) = Facing(me.Rotation?.Yaw ?? 0);
        (int X, int Z)[] cells = [(x + dx, z + dz), (x - dz, z + dx), (x + dz, z - dx), (x - dx, z - dz)];

        // 1) Do lado, na altura dos pés; 2) do lado, na altura da cabeça (em cima de um degrau/borda).
        foreach (var level in new[] { y, y + 1 })
        {
            foreach (var (cx, cz) in cells)
            {
                var cell = BlockAt(cx, level, cz);
                var placed = await Autopilot.PlaceAsync(ctx, cell, blockId, ct);
                if (placed.Success)
                {
                    await Hero.RefreshInventoryAsync(ctx, ct);
                    return cell;
                }

                if (placed.Degraded)
                {
                    return null;
                }
            }
        }

        // 3) Tudo fechado (dentro do buraco que ele cavou): abre um nicho na parede — como o jogador faria — e põe ali.
        //    O piloto recusa bloco de construção ("protected"), então só cava pedra/terra natural.
        foreach (var (cx, cz) in cells)
        {
            var cell = BlockAt(cx, y, cz);
            var dug = await Autopilot.MineBlockAsync(ctx, cell, collect: true, ct);
            if (dug.Degraded)
            {
                return null;
            }

            if (!dug.Success)
            {
                continue;
            }

            var placed = await Autopilot.PlaceAsync(ctx, cell, blockId, ct);
            if (placed.Success)
            {
                await Hero.RefreshInventoryAsync(ctx, ct);
                return cell;
            }
        }

        return null;
    }

    /// <summary>
    /// A habilidade "colocar": <paramref name="where"/> = frente (padrão), acima, abaixo ou cercar (fecha um abrigo 1x1 em
    /// volta: 4 lados na altura dos pés e da cabeça, mais o teto).
    /// </summary>
    public static async Task<SkillResult> PlaceAsync(ISkillContext s, string block, string where, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: false) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        var id = PlayerItems.FirstCarried(inv, block) ?? PlayerItems.CraftIdFor(block, inv);
        if (id is null || PlayerItems.Count(inv, id) == 0)
        {
            return SkillResult.Fail($"não tenho {PlayerItems.Label(block)} para colocar");
        }

        var me = await Hero.ReadSelfAsync(ctx, ct);
        if (me?.Position is null)
        {
            return SkillResult.Fail("não sei onde estou");
        }

        var (x, y, z) = Cell(me.Position);
        switch (PlayerItems.Key(where))
        {
            case "cercar" or "abrigo" or "em_volta":
                return await EncloseAsync(s, (x, y, z), block, ct);

            case "acima" or "teto":
                return Result(await Autopilot.PlaceAsync(ctx, BlockAt(x, y + 2, z), id, ct), $"{PlayerItems.Label(id)} acima");

            case "abaixo" or "chao":
                return Result(await Autopilot.PlaceAsync(ctx, BlockAt(x, y - 1, z), id, ct), $"{PlayerItems.Label(id)} no chão");

            default:
                var placed = await PlaceNearAsync(ctx, id, ct);
                if (placed is null)
                {
                    return SkillResult.Fail($"não achei onde pôr {PlayerItems.Label(id)}");
                }

                if (PlayerItems.PathOf(id) is "crafting_table" or "furnace" or "chest")
                {
                    PlayerMemory.MarkPlace(ctx, PlayerItems.PathOf(id) switch { "crafting_table" => "mesa", "furnace" => "fornalha", _ => "bau" }, placed);
                }

                return SkillResult.Ok($"coloquei {PlayerItems.Label(id)}");
        }

        static SkillResult Result(TaskOutcome outcome, string what) =>
            outcome.Success || IsOccupied(outcome) ? SkillResult.Ok($"coloquei {what}") : SkillResult.Fail($"não deu para pôr {what}: {outcome.Reason}");
    }

    // Abrigo 1x1: os 4 lados (pés e cabeça) e o teto. Lugar já ocupado conta como fechado.
    private static async Task<SkillResult> EncloseAsync(ISkillContext s, (int X, int Y, int Z) at, string block, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var (x, y, z) = at;
        (int X, int Y, int Z)[] cells =
        [
            (x + 1, y, z), (x - 1, y, z), (x, y, z + 1), (x, y, z - 1),
            (x + 1, y + 1, z), (x - 1, y + 1, z), (x, y + 1, z + 1), (x, y + 1, z - 1),
            (x, y + 2, z),
        ];
        var placed = new List<Vec3>();
        var closed = 0;
        foreach (var (cx, cy, cz) in cells)
        {
            var id = PlayerItems.FirstCarried(Hero.Inventory, block) ?? PlayerItems.FirstCarried(Hero.Inventory, "blocos");
            if (id is null)
            {
                break;
            }

            var cell = BlockAt(cx, cy, cz);
            var put = await Autopilot.PlaceAsync(ctx, cell, id, ct);
            if (put.Success)
            {
                placed.Add(cell);
                closed++;
                await Hero.RefreshInventoryAsync(ctx, ct);
            }
            else if (put.Degraded)
            {
                return SkillResult.Fail(put.Reason ?? "o jogo não deixa colocar agora");
            }
            else
            {
                closed++; // o jogo recusou por lugar ocupado (terreno) — já está fechado ali
            }

            s.Report($"fechando o abrigo: {closed}/{cells.Length}", (double)closed / cells.Length);
        }

        Hero.SetShelter(placed);
        if (Hero.Position is { } here)
        {
            PlayerMemory.MarkPlace(ctx, "abrigo", here);
        }

        return closed >= cells.Length - 1
            ? SkillResult.Ok($"abrigo fechado ({placed.Count} blocos colocados)", Data(("colocados", placed.Count)))
            : SkillResult.Fail($"o abrigo ficou aberto ({closed}/{cells.Length}): faltam blocos");
    }

    /// <summary>Quebra os blocos do abrigo (de manhã) e recolhe.</summary>
    public static async Task<SkillResult> BreakShelterAsync(ISkillContext s, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var blocks = Hero.ShelterBlocks;
        if (blocks.Count == 0)
        {
            return SkillResult.Ok("não há abrigo para abrir");
        }

        var broken = 0;
        foreach (var block in blocks.OrderBy(b => b.Y))
        {
            s.Report($"abrindo o abrigo: {broken}/{blocks.Count}", (double)broken / blocks.Count);
            var mined = await Autopilot.MineBlockAsync(ctx, block, collect: true, ct);
            if (mined.Success)
            {
                broken++;
            }
        }

        Hero.SetShelter([]);
        await Autopilot.CollectAsync(ctx, 3, ct);
        return SkillResult.Ok($"abri o abrigo ({broken} blocos de volta)");
    }

    private static bool IsOccupied(TaskOutcome outcome) =>
        outcome.ReasonHas("occupied", "ocupad", "not_air", "not air", "solid", "replace", "blocked");

    // ------------------------------------------------------------------ comer

    /// <summary>Come até ficar satisfeito (até 3 vezes). Sem comida: recolhe o que está no chão e, com <paramref name="hunt"/>, caça.</summary>
    public static async Task<SkillResult> EatAsync(ISkillContext s, string? item, bool hunt, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        if (inv is { HasHunger: true } && Hero.FoodPoints >= Hero.FoodScale)
        {
            return SkillResult.Ok("estou satisfeito");
        }

        if (!PlayerItems.Has(inv, "comida"))
        {
            if (Autopilot.CanDrive(ctx))
            {
                await Autopilot.CollectAsync(ctx, 8, ct);
                inv = await Hero.RefreshInventoryAsync(ctx, ct);
            }

            if (!PlayerItems.Has(inv, "comida") && hunt)
            {
                var hunted = await HuntAsync(s, 2, ct);
                if (!hunted.Success)
                {
                    return SkillResult.Fail($"sem comida: {hunted.Reason}");
                }

                inv = Hero.Inventory;
            }

            if (!PlayerItems.Has(inv, "comida"))
            {
                return SkillResult.Fail("sem comida na mochila");
            }
        }

        var before = Hero.FoodPoints;
        var itemId = string.IsNullOrWhiteSpace(item) || PlayerItems.Key(item) == "comida" ? null : PlayerItems.FullId(PlayerItems.Key(item));
        for (var meal = 0; meal < 3 && Hero.FoodPoints < 17; meal++)
        {
            s.Report($"comendo (fome {Hero.FoodPoints:0}/20)");
            if (Autopilot.CanDrive(ctx))
            {
                var eaten = await Autopilot.EatAsync(ctx, itemId, ct);
                if (eaten.ReasonHas("not_hungry"))
                {
                    break;
                }

                if (!eaten.Success && !eaten.Interrupted)
                {
                    return meal == 0 ? SkillResult.Fail($"não consegui comer: {eaten.Reason}") : SkillResult.Ok($"comi: fome {before:0} → {Hero.FoodPoints:0}");
                }
            }
            else if (!await HeroCombat.EatFromHotbarAsync(ctx, ct))
            {
                return SkillResult.Fail("não consegui comer (sem o piloto automático e sem comida na barra)");
            }

            await Hero.RefreshInventoryAsync(ctx, ct);
            if (!PlayerItems.Has(Hero.Inventory, "comida") || inv is not { HasHunger: true })
            {
                break;
            }
        }

        return SkillResult.Ok($"comi: fome {before:0} → {Hero.FoodPoints:0}", Data(("fome", Hero.FoodPoints)));
    }

    // ------------------------------------------------------------------ procurar

    /// <summary>
    /// Acha o melhor lugar NOVO (caverna, ravina, montanha; "lugar" = qualquer um) ou onde um material está à vista, vai até
    /// lá e lembra. Anéis até 64 m; com <paramref name="maxDistance"/> além disso (o padrão é o teto da expedição), sai em
    /// expedição até achar.
    /// </summary>
    public static async Task<SkillResult> SearchAsync(ISkillContext s, string alvo, double maxDistance, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var deadline = StepDeadline(s);
        var key = PlayerItems.Key(alvo);
        var shape = key switch
        {
            "caverna" or "cavernas" or "gruta" => SiteKinds.Cave,
            "ravina" or "ravinas" or "fenda" => SiteKinds.Ravine,
            "montanha" or "montanhas" or "paredao" or "encosta" => SiteKinds.Mountain,
            "lugar" or "lugares" or "qualquer" or "novo" or "lugar_novo" => string.Empty, // qualquer lugar novo
            _ => null,
        };
        var material = shape is null ? PlayerItems.ObtainTargetFor(alvo) : null;
        var scanTarget = shape ?? material?.Scan ?? PlayerItems.FullId(key);
        var label = shape is null ? material?.Label ?? PlayerItems.Label(alvo) : shape.Length == 0 ? "um lugar novo" : PlaceWord(shape)[2..];
        var prefix = shape is { Length: > 0 } ? PlayerItems.Key(label) : null;
        var known = PlayerMemory.PlaceNames(ctx).Where(n => prefix is null || n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n => PlayerMemory.Place(ctx, n)).OfType<Vec3>().ToList();

        // O que o scan daqui acha (um lugar NOVO, longe dos já visitados: explorar é conhecer; ou o material mais perto).
        async Task<(Vec3 Spot, string? Kind)?> SpotAsync(double radius, CancellationToken token)
        {
            var scan = await Autopilot.ScanAsync(ctx, scanTarget, radius, sites: true, token);
            if (shape is not null)
            {
                var site = BestSites(scan.Sites.Where(x => shape.Length == 0 || x.Kind == shape || string.IsNullOrEmpty(x.Kind)))
                    .FirstOrDefault(x => known.All(k => k.DistanceTo(x.Position) > 16));
                if (site is null)
                {
                    return null;
                }

                return (site.Position, site.Kind);
            }

            if (scan.Blocks.Count == 0 || Hero.Position is not { } here)
            {
                return null;
            }

            return (scan.Blocks.OrderBy(b => b.Position.DistanceTo(here)).First().Position, (string?)null);
        }

        // Vai até lá e lembra.
        async Task<bool> ReachAsync((Vec3 Spot, string? Kind) found, CancellationToken token)
        {
            var went = await GoToAsync(s, found.Spot, 3, label, token);
            if (!went.Success)
            {
                return false;
            }

            if (shape is not null)
            {
                var word = PlayerItems.Key(found.Kind is { Length: > 0 } kind ? PlaceWord(kind)[2..] : label);
                var name = $"{word}_{PlayerMemory.PlaceNames(ctx).Count(n => n.StartsWith(word, StringComparison.Ordinal)) + 1}";
                PlayerMemory.MarkPlace(ctx, name, found.Spot);
                PlayerMemory.Note(ctx, $"Achei {label} em ({found.Spot.X:0}, {found.Spot.Y:0}, {found.Spot.Z:0}) e marquei como \"{name}\".", "lugar", 0.6);
            }
            else if (material is not null)
            {
                PlayerMemory.Found(ctx, material.Key, material.Label, found.Spot);
            }

            return true;
        }

        SkillResult Reached((Vec3 Spot, string? Kind) found) =>
            SkillResult.Ok($"achei {label} e cheguei lá", Data(("x", found.Spot.X), ("y", found.Spot.Y), ("z", found.Spot.Z)));

        var near = Math.Min(ScanReach, Math.Max(16, maxDistance));
        foreach (var ring in Rings.Where(r => r <= near))
        {
            s.Report($"procurando {label} até {ring:0} m");
            if (await SpotAsync(ring, ct) is { } found && await ReachAsync(found, ct))
            {
                return Reached(found);
            }
        }

        if (maxDistance <= ScanReach)
        {
            return SkillResult.Fail($"não achei {label} novo até {near:0} m");
        }

        // Longe: expedição numa direção ainda não explorada, procurando a cada parada.
        (Vec3 Spot, string? Kind)? reached = null;
        var trip = await ExpeditionAsync(s, "procurar:" + (shape is null ? key : shape.Length == 0 ? "lugar" : shape), label, async token =>
        {
            if (await SpotAsync(ScanReach, token) is { } found && await ReachAsync(found, token))
            {
                reached = found;
                return true;
            }

            return false;
        }, Math.Min(maxDistance, PlayerOptions.ExpeditionLimit(ctx)), deadline, ct);
        return reached is { } spot
            ? Reached(spot)
            : SkillResult.Fail($"não achei {label} novo até {ScanReach:0} m nem na expedição ({trip.Reason ?? $"andei {trip.Walked:0} m"})");
    }

    // ------------------------------------------------------------------ expedição (longe de casa)

    /// <summary>Como terminou uma expedição: achou?, quanto andou e por que parou (nulo = achou).</summary>
    public sealed record Expedition(bool Found, double Walked, string? Reason);

    /// <summary>
    /// EXPEDIÇÃO (veja o topo): escolhe a direção (<see cref="PickHeading"/>), anda em trechos de
    /// <see cref="ExpeditionLeg"/> m e, a cada parada, chama <paramref name="lookHere"/> (o scan, a caça: verdadeiro = achou
    /// e terminou). Trecho travado (água, penhasco, sem caminho) = vira (60°, −60°, 120°...). Lembra a trilha e onde não
    /// tinha (<paramref name="key"/>). Para em <paramref name="limit"/> m andados, em <paramref name="deadline"/>, à noite,
    /// com fome ou ferido (<see cref="StopReason"/>) — ou quando o plano é cancelado (o token).
    /// </summary>
    public static async Task<Expedition> ExpeditionAsync(
        ISkillContext s, string key, string label, Func<CancellationToken, Task<bool>> lookHere, double limit, DateTimeOffset deadline, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var start = await Hero.PositionAsync(ctx, ct);
        if (start is null)
        {
            return new Expedition(false, 0, "não sei onde estou (sem player.query)");
        }

        if (StopReason(key, deadline) is { } early)
        {
            return new Expedition(false, 0, $"não saí: {early}");
        }

        PlayerMemory.NoneHere(ctx, key, start);
        var heading = PickHeading(ctx, start, key, limit);
        var cap = double.IsPositiveInfinity(limit) ? "sem teto" : $"até {limit:0} m";
        PlayerVoice.Say(ctx, $"Não tem {label} por aqui: vou explorar para o {Compass(heading)}.");
        ctx.Log.Info($"expedição atrás de {label}: para o {Compass(heading)} ({cap}).");

        var walked = 0.0;
        var stuck = 0;
        var course = heading;
        while (limit - walked >= StuckLeg)
        {
            if (StopReason(key, deadline) is { } stop)
            {
                Remember(ctx, $"Expedição atrás de {label}: parei depois de {walked:0} m ({stop}).");
                return new Expedition(false, walked, $"parei depois de {walked:0} m: {stop}");
            }

            var here = await Hero.PositionAsync(ctx, ct);
            if (here is null)
            {
                return new Expedition(false, walked, "não sei onde estou (sem player.query)");
            }

            var leg = Math.Min(ExpeditionLeg, limit - walked);
            var goal = new Vec3(here.X + (Math.Cos(heading) * leg), here.Y, here.Z + (Math.Sin(heading) * leg));
            s.Report($"expedição atrás de {label}: {walked:0} m andados ({cap}), indo para o {Compass(heading)}",
                double.IsPositiveInfinity(limit) ? null : Math.Clamp(walked / limit, 0, 1));
            var went = await GoToAsync(s, goal, 10, $"o próximo trecho ({Compass(heading)})", ct);
            if (went.Degraded)
            {
                return new Expedition(false, walked, went.Reason);
            }

            var now = await Hero.PositionAsync(ctx, ct) ?? here;
            var moved = Flat(now).DistanceTo(Flat(here));
            walked += moved;
            if (moved < StuckLeg)
            {
                // Travado: tenta outra direção a partir da que vinha.
                if (stuck >= Detours.Length)
                {
                    Remember(ctx, $"Expedição atrás de {label}: travei depois de {walked:0} m (água, penhasco ou sem caminho em volta).");
                    return new Expedition(false, walked, $"travei depois de {walked:0} m ({went.Reason ?? "sem caminho"})");
                }

                heading = course + (Detours[stuck++] * Math.PI / 180);
                continue;
            }

            stuck = 0;
            course = heading;
            PlayerMemory.Explored(ctx, now);
            if (await lookHere(ct))
            {
                Remember(ctx, $"Expedição: achei {label} a {Flat(now).DistanceTo(Flat(start)):0} m de onde saí (andei {walked:0} m para o {Compass(course)}).");
                return new Expedition(true, walked, null);
            }

            PlayerMemory.NoneHere(ctx, key, now);
            heading = course + ((Random.Shared.NextDouble() - 0.5) * Math.PI / 6); // ±15°: não andar numa reta perfeita
        }

        Remember(ctx, $"Expedição atrás de {label}: andei {walked:0} m (o teto) e não achei.");
        return new Expedition(false, walked, $"andei {walked:0} m (o teto da expedição) e não achei");
    }

    /// <summary>Expedição atrás de um bloco: a cada parada, scan de 64 m e minera o que achar até ter <paramref name="goal"/>.</summary>
    public static async Task<(int Have, Expedition Trip)> MineFarAsync(
        ISkillContext s, ObtainTarget target, int goal, double limit, DateTimeOffset deadline, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var have = PlayerItems.Count(Hero.Inventory, target.CountKey);
        var trip = await ExpeditionAsync(s, target.Key, target.Label, async token =>
        {
            var scan = await Autopilot.ScanAsync(ctx, target.Scan, ScanReach, sites: true, token);
            RememberSites(ctx, scan.Sites);
            if (scan.Blocks.Count == 0)
            {
                return false;
            }

            var (now, _, where) = await MineHitsAsync(s, target, scan.Blocks, goal, token);
            have = now;
            if (where is not null)
            {
                PlayerMemory.Found(ctx, target.Key, target.Label, where);
            }

            return have >= goal;
        }, limit, deadline, ct);
        return (have, trip);
    }

    /// <summary>
    /// A direção de uma expedição (radianos no plano X/Z: 0 = leste, π/2 = sul): para onde já achou <paramref name="key"/>,
    /// se lembra e fica longe (até o teto); senão, das 16 direções, a menos explorada — a 160 m dali, o mais longe possível
    /// da trilha das expedições, dos lugares lembrados (a casa) e das regiões onde já não tinha.
    /// </summary>
    public static double PickHeading(ScriptContext ctx, Vec3 here, string key, double limit)
    {
        var flat = Flat(here);
        if (PlayerMemory.FoundAt(ctx, key) is { } spot && Flat(spot).DistanceTo(flat) is var far && far > 96 && far <= limit)
        {
            return Math.Atan2(spot.Z - here.Z, spot.X - here.X);
        }

        var known = PlayerMemory.ExploredPoints(ctx)
            .Concat(PlayerMemory.EmptyPoints(ctx, key))
            .Concat(PlayerMemory.PlaceNames(ctx).Select(n => PlayerMemory.Place(ctx, n)).OfType<Vec3>().Select(Flat))
            .ToList();
        var offset = Random.Shared.NextDouble() * Math.PI / 8;
        var best = offset;
        var bestScore = double.PositiveInfinity;
        for (var i = 0; i < 16; i++)
        {
            var heading = offset + (i * Math.PI / 8);
            var probe = new Vec3(here.X + (Math.Cos(heading) * 160), 0, here.Z + (Math.Sin(heading) * 160));
            var score = known.Sum(k => Math.Exp(-k.DistanceTo(probe) / 80)) + (Random.Shared.NextDouble() * 0.05);
            if (score < bestScore)
            {
                bestScore = score;
                best = heading;
            }
        }

        return best;
    }

    /// <summary>Por que a expedição deve parar agora (nulo = segue): o prazo do passo, a noite, a fome, a vida.</summary>
    private static string? StopReason(string key, DateTimeOffset deadline)
    {
        if (DateTimeOffset.UtcNow >= deadline)
        {
            return "o prazo do passo está acabando";
        }

        if (Hero.IsNight && !Hero.Sheltered)
        {
            return "anoiteceu (longe de casa, de noite, é perigoso)";
        }

        if (key != "comida" && Hero.FoodPoints <= 6)
        {
            return "estou com fome";
        }

        return Hero.Health < 0.5 ? "estou ferido" : null;
    }

    /// <summary>Até quando o passo pode trabalhar: o prazo dele (o da receita, senão o padrão de 5 min) menos uma folga.</summary>
    public static DateTimeOffset StepDeadline(ISkillContext s) =>
        DateTimeOffset.UtcNow + (s.Step.Timeout is { } timeout && timeout > TimeSpan.Zero ? timeout : PlanRun.DefaultStepTimeout) - DeadlineMargin;

    /// <summary>Lugares novos que o scan viu de passagem (caverna, ravina, paredão à vista): marca um por parada.</summary>
    private static void RememberSites(ScriptContext ctx, IReadOnlyList<ScanSite> sites)
    {
        var places = PlayerMemory.PlaceNames(ctx);
        var known = places.Select(n => PlayerMemory.Place(ctx, n)).OfType<Vec3>().ToList();
        var site = BestSites(sites.Where(x => x.Visible && !string.IsNullOrEmpty(x.Kind)))
            .FirstOrDefault(x => known.All(k => k.DistanceTo(x.Position) > 24));
        if (site is null)
        {
            return;
        }

        var word = PlayerItems.Key(PlaceWord(site.Kind)[2..]);
        var count = places.Count(n => n.StartsWith(word, StringComparison.Ordinal));
        if (count >= 12)
        {
            return; // já conhece bastantes deste tipo
        }

        var name = $"{word}_{count + 1}";
        PlayerMemory.MarkPlace(ctx, name, site.Position);
        PlayerMemory.Note(ctx, $"Vi {PlaceWord(site.Kind)} em ({site.Position.X:0}, {site.Position.Y:0}, {site.Position.Z:0}) e marquei como \"{name}\".", "lugar", 0.5);
    }

    private static void Remember(ScriptContext ctx, string text)
    {
        ctx.Log.Info(text);
        PlayerMemory.Note(ctx, text, "expedicao", 0.55);
    }

    /// <summary>A direção em palavras (8 rumos; +X = leste, +Z = sul no Minecraft).</summary>
    private static string Compass(double heading)
    {
        string[] names = ["leste", "sudeste", "sul", "sudoeste", "oeste", "noroeste", "norte", "nordeste"];
        var turn = heading / (2 * Math.PI);
        return names[(int)Math.Round((turn - Math.Floor(turn)) * 8) % 8];
    }

    /// <summary>O ponto no plano (y = 0): as distâncias da expedição não contam a altura.</summary>
    private static Vec3 Flat(Vec3 p) => new(p.X, 0, p.Z);

    // ------------------------------------------------------------------ escada e túnel

    /// <summary>Escada para baixo até <paramref name="targetY"/> (no máximo <paramref name="maxSteps"/> degraus).</summary>
    public static async Task<TaskOutcome> StaircaseAsync(ISkillContext s, int targetY, int maxSteps, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: false) is { } missing)
        {
            return TaskOutcome.Fail(missing, degraded: true);
        }

        var me = await Hero.ReadSelfAsync(ctx, ct);
        if (me?.Position is null)
        {
            return TaskOutcome.Fail("não sei onde estou");
        }

        var (dx, dz) = Facing(me.Rotation?.Yaw ?? 0);
        var (x, y, z) = Cell(me.Position);
        var startY = y;
        var steps = 0;
        var stuck = 0;
        while (y > targetY && steps < maxSteps)
        {
            ct.ThrowIfCancellationRequested();
            if (Hero.Health < 0.35)
            {
                return TaskOutcome.Fail($"vida baixa: parei de cavar em y={y}");
            }

            var nx = x + dx;
            var nz = z + dz;
            foreach (var cy in new[] { y + 1, y, y - 1 })
            {
                if (await DigCellAsync(ctx, BlockAt(nx, cy, nz), ct) is { } danger)
                {
                    return danger;
                }
            }

            if (PlayerItems.FirstCarried(Hero.Inventory, "blocos") is { } floor)
            {
                await Autopilot.PlaceAsync(ctx, BlockAt(nx, y - 2, nz), floor, ct); // buraco embaixo? vira chão ("ocupado" = já tem)
            }

            var walked = await Autopilot.WalkAsync(ctx, [StandAt(nx, y - 1, nz)], 0.3, false, ct);
            if (walked.Interrupted)
            {
                await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
            }

            var now = await Hero.PositionAsync(ctx, ct);
            if (now is null)
            {
                return TaskOutcome.Fail("não sei onde estou");
            }

            var cell = Cell(now);
            if (cell.Y >= y)
            {
                if (++stuck >= 3)
                {
                    return TaskOutcome.Fail($"a escada travou em y={y} ({walked.Reason ?? "não consegui descer"})");
                }

                continue;
            }

            stuck = 0;
            (x, y, z) = cell;
            steps++;
            s.Report($"cavando escada: y={y} (meta y={targetY})", Math.Clamp((double)(startY - y) / Math.Max(1, startY - targetY), 0, 1));
            if (steps % 8 == 0)
            {
                await Hero.RefreshInventoryAsync(ctx, ct);
            }
        }

        return TaskOutcome.Ok();
    }

    /// <summary>Túnel reto de 2 de altura, <paramref name="length"/> blocos para a frente (mineração em galeria).</summary>
    public static async Task<TaskOutcome> TunnelAsync(ISkillContext s, int length, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var me = await Hero.ReadSelfAsync(ctx, ct);
        if (me?.Position is null)
        {
            return TaskOutcome.Fail("não sei onde estou");
        }

        var (dx, dz) = Facing(me.Rotation?.Yaw ?? 0);
        var (x, y, z) = Cell(me.Position);
        for (var step = 0; step < length; step++)
        {
            if (Hero.Health < 0.35)
            {
                return TaskOutcome.Fail("vida baixa: parei o túnel");
            }

            var nx = x + dx;
            var nz = z + dz;
            foreach (var cy in new[] { y + 1, y })
            {
                if (await DigCellAsync(ctx, BlockAt(nx, cy, nz), ct) is { } danger)
                {
                    return danger;
                }
            }

            if (PlayerItems.FirstCarried(Hero.Inventory, "blocos") is { } floor)
            {
                await Autopilot.PlaceAsync(ctx, BlockAt(nx, y - 1, nz), floor, ct);
            }

            var walked = await Autopilot.WalkAsync(ctx, [StandAt(nx, y, nz)], 0.3, false, ct);
            if (!walked.Success && !walked.Interrupted)
            {
                return TaskOutcome.Fail($"o túnel travou ({walked.Reason})");
            }

            (x, z) = (nx, nz);
            s.Report($"túnel: {step + 1}/{length}", (double)(step + 1) / length);
        }

        return TaskOutcome.Ok();
    }

    // Quebra uma célula da escada/túnel. Nulo = pode seguir (quebrou, já era ar ou outra falha sem perigo).
    private static async Task<TaskOutcome?> DigCellAsync(ScriptContext ctx, Vec3 block, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var dug = await Autopilot.MineBlockAsync(ctx, block, collect: true, ct);
            if (dug.Success)
            {
                return null;
            }

            if (dug.Interrupted)
            {
                await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
                continue;
            }

            if (dug.Degraded)
            {
                return dug;
            }

            if (dug.ReasonHas("no_block", "air", "empty", "nothing", "vazio", "nada"))
            {
                return null;
            }

            if (dug.ReasonHas("lava", "danger", "perigo", "water", "agua", "água", "protected", "protegid"))
            {
                return TaskOutcome.Fail($"perigo ao cavar ({dug.Reason})");
            }

            return dug.ReasonHas("missing_tool") ? TaskOutcome.Fail($"ferramenta errada para cavar ({dug.Reason})") : null;
        }

        return null;
    }

    // ------------------------------------------------------------------ esperar

    /// <summary>Espera <paramref name="seconds"/> (ou até a condição <paramref name="until"/>: "dia", "vida>=80"...).</summary>
    public static async Task<SkillResult> WaitAsync(ISkillContext s, double seconds, string? until, CancellationToken ct)
    {
        var total = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 900));
        var end = DateTimeOffset.UtcNow + total;
        while (DateTimeOffset.UtcNow < end)
        {
            if (until is not null && PlayerConditions.Check(until))
            {
                return SkillResult.Ok($"pronto: {until}");
            }

            var left = end - DateTimeOffset.UtcNow;
            s.Report(until is null ? $"esperando: {left.TotalSeconds:0} s" : $"esperando \"{until}\" (até {left.TotalSeconds:0} s)",
                Math.Clamp(1 - (left / total), 0, 1));
            await Task.Delay(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), ct);
        }

        return SkillResult.Ok(until is null ? $"esperei {total.TotalSeconds:0} s" : $"esperei {total.TotalSeconds:0} s (\"{until}\" ainda não)");
    }

    /// <summary>Enquanto durar, informa o andamento a cada 5 s (uma espera longa do jogo, como fundir, não vira "parado").</summary>
    public static IDisposable KeepReporting(ISkillContext s, string text)
    {
        var stop = new CancellationTokenSource();
        var token = stop.Token;
        _ = Task.Run(async () =>
        {
            var started = DateTimeOffset.UtcNow;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    s.Report($"{text} ({(DateTimeOffset.UtcNow - started).TotalSeconds:0} s)");
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        return new Stopper(stop);
    }

    // Só cancela (sem timer, o CancellationTokenSource não precisa de Dispose — e o laço ainda pode olhar o token).
    private sealed class Stopper : IDisposable
    {
        private readonly CancellationTokenSource _stop;

        public Stopper(CancellationTokenSource stop)
        {
            _stop = stop;
        }

        public void Dispose() => _stop.Cancel();
    }
}
