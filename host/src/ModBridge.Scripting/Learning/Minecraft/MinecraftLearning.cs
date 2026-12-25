using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

/// <summary>
/// Pacote pronto do Minecraft para os reflexos do parceiro (o companheiro do ModBridge): a percepção de combate
/// (<see cref="CombatPerception"/>), as ações (<see cref="CompanionCombatActions"/>), a tabela de impactos
/// (<see cref="CompanionImpacts"/>) e o bom senso inicial (<see cref="UseDefaults"/>). O jeito mais curto é herdar
/// <see cref="MinecraftCompanionReflex"/>; peça por peça:
/// <code>
/// [Reflex("parceiro-combate")]
/// public sealed class CombatReflex : ReflexBrain&lt;CompanionSense&gt;
/// {
///     protected override void Configure(ReflexBuilder&lt;CompanionSense&gt; r, ScriptContext ctx)
///     {
///         r.Perception(MinecraftLearning.CombatPerception);
///         r.Actions(MinecraftLearning.CompanionCombatActions);
///         r.Impacts(MinecraftLearning.CompanionImpacts);
///         MinecraftLearning.UseDefaults(r);
///     }
/// }
/// </code>
/// Cada propriedade devolve uma cópia nova: mexer nela (acrescentar uma característica, trocar um impacto) não muda a
/// de outro reflexo.
/// </summary>
public static partial class MinecraftLearning
{
    /// <summary>Faixas da distância da ameaça (blocos): 0-2, 2-4, 4-8, 8-16, 16+.</summary>
    public static readonly double[] ThreatDistanceEdges = [0, 2, 4, 8, 16];

    /// <summary>Faixas da vida (%): 0-30, 30-60, 60-100.</summary>
    public static readonly double[] HealthEdges = [0, 30, 60, 100];

    /// <summary>Faixas da distância do dono (blocos): 0-4, 4-8, 8-16, 16-24, 24+.</summary>
    public static readonly double[] OwnerDistanceEdges = [0, 4, 8, 16, 24];

    /// <summary>Vida abaixo disto (fração) = perigo crítico (sem exploração) — a minha ou a do dono.</summary>
    public const double CriticalHealth = 0.3;

    /// <summary>
    /// A percepção de combate com o parceiro automático: o companheiro do jogador local (o mais perto dele, se houver
    /// vários) e o dono dele. Para escolher o parceiro, use <see cref="CreateCombatPerception"/>.
    /// </summary>
    public static Perception<CompanionSense> CombatPerception => CreateCombatPerception();

    /// <summary>As ações de combate do parceiro: atacar, fugir, recuar, pular, ir_para_agua, bloquear, arco (e "nada", do núcleo).</summary>
    public static ActionSet<CompanionSense> CompanionCombatActions => CreateCompanionCombatActions();

    /// <summary>A tabela padrão de impactos do parceiro (o que é bom ou ruim; editável no Studio).</summary>
    public static ImpactSet CompanionImpacts => CreateCompanionImpacts();

    /// <summary>
    /// A percepção de combate (características, combinação, chave, perigo crítico, quem é quem e as categorias).
    /// </summary>
    /// <param name="companionId">
    /// Quem é o parceiro (a cada tique). Nulo = automático; um seletor que devolve nulo ou vazio = "agora não há
    /// parceiro" (não percebe, não age).
    /// </param>
    /// <param name="ownerId">Quem é o dono. Nulo (ou o seletor devolvendo nulo) = o do companheiro, senão o jogador local.</param>
    public static Perception<CompanionSense> CreateCombatPerception(
        Func<ScriptContext, string?>? companionId = null,
        Func<ScriptContext, string?>? ownerId = null)
    {
        var p = Perception<CompanionSense>.Create((ctx, ct) => CompanionSensing.ReadAsync(ctx, companionId, ownerId, ct));

        // A ordem aqui é a ordem da frase canônica (nível 2): ameaça, eu, dono, lugar, equipamento.
        p.Category(CombatFeatures.ThreatType, s => s.Threat?.ShortType, "ameaça")
         .Category(CombatFeatures.ThreatCategory, s => s.Threat?.Category, "tipo da ameaça")
         .Buckets(CombatFeatures.ThreatDistance, s => s.Threat?.Distance, ThreatDistanceEdges, "distância da ameaça", "blocos")
         .Category(CombatFeatures.ThreatDirection, s => s.Threat?.Direction, "direção da ameaça")
         .Category(CombatFeatures.ThreatCount, s => CountLabel(s.ThreatCount), "ameaças por perto")
         .Category(CombatFeatures.ThreatAim, s => s.Threat?.Aim, "a ameaça mira em")
         .Flag(CombatFeatures.CreeperSwelling, s => IsCreeper(s.Threat) ? s.Threat!.Swelling : null, "creeper chiando")
         .Flag(CombatFeatures.ProvocableAngry, s => s.Threat is { Category: MobKinds.Provocavel } t ? t.Angry : null, "provocável irritado")
         .Buckets(CombatFeatures.MyHealth, s => Percent(s.Self.HealthPct), HealthEdges, "minha vida", "%")
         .Flag(CombatFeatures.MeAttacked, s => s.Self.AttackedRecently, "levei golpe agora")
         .Buckets(CombatFeatures.OwnerDistance, s => s.Owner is { } o && double.IsFinite(o.Distance) ? o.Distance : null, OwnerDistanceEdges, "distância do dono", "blocos")
         .Buckets(CombatFeatures.OwnerHealth, s => s.Owner is { Dead: false } o ? Percent(o.HealthPct) : null, HealthEdges, "vida do dono", "%")
         .Flag(CombatFeatures.OwnerAttacked, s => s.Owner?.AttackedRecently, "dono atacado")
         .Flag(CombatFeatures.InWater, s => s.Self.InWater, "na água")
         .Flag(CombatFeatures.WaterNear, s => s.Self.WaterNear, "água perto")
         .Flag(CombatFeatures.DropNear, s => s.Self.DropNear, "queda perto")
         .Flag(CombatFeatures.LavaNear, s => s.Self.LavaNear, "lava perto")
         .Flag(CombatFeatures.Night, s => s.World.IsNight, "noite")
         .Category(CombatFeatures.Hand, s => s.Self.Hand, "mão")
         .Flag(CombatFeatures.Shield, s => s.Self.HasShield, "escudo")
         .Flag(CombatFeatures.BowAndArrows, s => s.Self.CanShoot, "arco e flechas")
         .Cross(CombatFeatures.ThreatType, CombatFeatures.ThreatDistance)
         .Key(
             CombatFeatures.ThreatType,
             CombatFeatures.ThreatCategory,
             CombatFeatures.ThreatDistance,
             CombatFeatures.CreeperSwelling,
             CombatFeatures.OwnerAttacked,
             CombatFeatures.MyHealth)
         .Describe(Situation)
         .Critical(IsCritical)
         .Entities(Involved)
         .Subject(s => s.Self.Id)
         .Owner(s => s.Owner?.Id)
         .Allies(s => s.Allies)
         .Categorize(type => MobKinds.Category(type));
        return p;
    }

    /// <summary>Perigo crítico (sem exploração): a minha vida ou a do dono abaixo de 30%.</summary>
    public static bool IsCritical(CompanionSense s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Self.HealthPct < CriticalHealth || s.Owner is { Dead: false } o && o.HealthPct < CriticalHealth;
    }

    /// <summary>As entidades envolvidas (crédito causal): a ameaça, o dono e quem bateu em mim ou nele.</summary>
    public static IEnumerable<string?> Involved(CompanionSense s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new[] { s.Threat?.Id, s.Owner?.Id, s.Owner?.LastAttackerId, s.Self.LastAttackerId }
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>
    /// O bom senso inicial do parceiro (pesos de antes de qualquer experiência) e as travas de código: nunca atacar o
    /// dono, um jogador ou outro parceiro; fugir na emergência (vida &lt; 15% com ameaça a menos de 10 blocos).
    /// <see cref="MinecraftCompanionReflex"/> já chama; o projeto ajusta por cima (mesmo par = o último vale).
    /// </summary>
    public static ReflexBuilder<CompanionSense> UseDefaults(ReflexBuilder<CompanionSense> r)
    {
        ArgumentNullException.ThrowIfNull(r);
        const string hostile = CombatFeatures.ThreatCategory + "=" + MobKinds.Hostil;
        const string provocable = CombatFeatures.ThreatCategory + "=" + MobKinds.Provocavel;
        const string creeper = CombatFeatures.ThreatType + "=creeper";
        const string swelling = CombatFeatures.CreeperSwelling + "=sim";

        // Hostil: atacar; provocável (já bravo): melhor não piorar.
        r.Prior(hostile, CombatActions.Attack, 1.0)
         .Prior(provocable, CombatActions.Attack, -1.5)
         .Prior(provocable, CombatActions.Retreat, 0.5)
         // Creeper: recuar e depois atacar (o exemplo da proposta: recuar 2,1 · atacar 0,8 · bloquear 0,4).
         .Prior(creeper, CombatActions.Retreat, 2.1)
         .Prior(creeper, CombatActions.Attack, -0.2)
         .Prior(creeper, CombatActions.Block, 0.4)
         .Prior(swelling, CombatActions.Retreat, 1.5)
         .Prior(swelling, CombatActions.Flee, 0.5)
         .Prior(swelling, CombatActions.Attack, -1.0)
         // Enderman: nunca vale a pena; warden: correr.
         .Prior(CombatFeatures.ThreatType + "=enderman", CombatActions.Attack, -2.0)
         .Prior(CombatFeatures.ThreatType + "=warden", CombatActions.Flee, 3.0)
         .Prior(CombatFeatures.ThreatType + "=warden", CombatActions.Attack, -3.0)
         // Dono apanhando: defender.
         .Prior(CombatFeatures.OwnerAttacked + "=sim", CombatActions.Attack, 0.5)
         .Prior(CombatFeatures.ThreatAim + "=" + ThreatAims.Owner, CombatActions.Attack, 0.5)
         // Vida baixa: fugir.
         .Prior(CombatFeatures.MyHealth + "=0-30", CombatActions.Flee, 1.5)
         .Prior(CombatFeatures.MyHealth + "=0-30", CombatActions.Attack, -0.5)
         // Perto de buraco ou lava, andar para trás/de lado é arriscado.
         .Prior(CombatFeatures.DropNear + "=sim", CombatActions.Dodge, -1.0)
         .Prior(CombatFeatures.DropNear + "=sim", CombatActions.Retreat, -0.5)
         .Prior(CombatFeatures.LavaNear + "=sim", CombatActions.Dodge, -1.0)
         .Prior(CombatFeatures.LavaNear + "=sim", CombatActions.Retreat, -0.5);

        // Atiradores: esquivar de lado e o escudo ajudam.
        foreach (var archer in new[] { "skeleton", "stray", "bogged", "parched", "pillager" })
        {
            r.Prior(CombatFeatures.ThreatType + "=" + archer, CombatActions.Dodge, 0.5)
             .Prior(CombatFeatures.ThreatType + "=" + archer, CombatActions.Block, 0.5);
        }

        r.Forbid(CombatActions.Attack).When(s => s.Threat is { CanBeAttacked: false })
            .Because("nunca atacar o dono, um jogador ou outro parceiro");
        r.Forbid(CombatActions.Bow).When(s => s.Threat is { CanBeAttacked: false })
            .Because("nunca atirar no dono, num jogador ou em outro parceiro");
        r.Force(CombatActions.Flee)
            .When(s => s.CanAct && s.Self.HealthPct < 0.15 && s.Threat is { IsOwner: false, Distance: < 10 })
            .Because("emergência: vida abaixo de 15% com ameaça a menos de 10 blocos → fugir");
        return r;
    }

    // ------------------------------------------------------------------ impactos

    private static ImpactSet CreateCompanionImpacts()
    {
        // Lembrete do Minecraft: entity.damaged traz source = VÍTIMA, target = ATACANTE e data.amount em pontos
        // (1 coração = 2 pontos): "−1 por coração" = PerAmount(−0,5). Em entity.died, source = quem morreu e target =
        // quem matou; em entity.target_changed, source = o mob e target = o novo alvo. Victim(...) olha o source e
        // Attacker(...) o target; TargetCategory/TargetType olham a OUTRA entidade do evento.
        return ImpactSet.Create()
            .Add(CombatImpacts.SelfHurt, "eu levo dano (−1 por coração)", i => i
                .On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5).Max(10))
            .Add(CombatImpacts.OwnerHurt, "o dono leva dano (−2 por coração)", i => i
                .On(EventTypes.EntityDamaged).Victim(Who.Owner).PerAmount(-1.0).Max(20))
            .Add(CombatImpacts.HitHostile, "dou dano num hostil (+0,5 por coração)", i => i
                .On(EventTypes.EntityDamaged).Attacker(Who.Self).TargetCategory(MobKinds.Hostil).PerAmount(0.25).Max(5))
            .Add(CombatImpacts.KilledHostile, "mato um hostil (+3)", i => i
                .On(EventTypes.EntityDied).Attacker(Who.Self).TargetCategory(MobKinds.Hostil).Value(3))
            .Add(CombatImpacts.HitProvocable, "bato num provocável: enderman, lobo, abelha, golem, piglin-zumbi... (−1)", i => i
                .On(EventTypes.EntityDamaged).Attacker(Who.Self).TargetCategory(MobKinds.Provocavel).Value(-1))
            .Add(CombatImpacts.ProvocableTargetsMe, "um provocável passa a mirar em mim (−1)", i => i
                .On(EventTypes.EntityTargetChanged).Attacker(Who.Self).TargetCategory(MobKinds.Provocavel).Value(-1))
            .Add(CombatImpacts.ProvocableTargetsOwner, "um provocável passa a mirar no dono (−1)", i => i
                .On(EventTypes.EntityTargetChanged).Attacker(Who.Owner).TargetCategory(MobKinds.Provocavel).Value(-1))
            .Add(CombatImpacts.ShutDown, "eu desligo (−10)", i => i
                .On(EventTypes.CompanionShutdown).Victim(Who.Self).Value(-10))
            .Add(CombatImpacts.OwnerDied, "o dono morre (−15)", i => i
                .On(EventTypes.EntityDied).Victim(Who.Owner).Value(-15))
            .Add(CombatImpacts.OwnerLowHealth, "dono com vida < 30% (−0,1/s)", i => i
                .While<CompanionSense>(s => s.Owner is { Dead: false } o && o.HealthPct < CriticalHealth).PerSecond(-0.1))
            .Add(CombatImpacts.FarFromOwner, "longe do dono, mais de 24 blocos (−0,05/s)", i => i
                .While<CompanionSense>(s => s.Owner is { } o && o.Distance > 24 && double.IsFinite(o.Distance)).PerSecond(-0.05))
            .Add(CombatImpacts.Fell, "caí mais de 3 blocos (−2)", i => i
                .On(EventTypes.EntityDamaged).Victim(Who.Self).Where(e => IsCause(e, "fall")).Value(-2).Causal(false))
            .Add(CombatImpacts.Lava, "entrei em lava (−5 a cada dano de lava)", i => i
                .On(EventTypes.EntityDamaged).Victim(Who.Self).Where(e => IsCause(e, "lava")).Value(-5).Causal(false));
    }

    /// <summary>A causa do dano é <paramref name="cause"/> (<c>"fall"</c> casa com <c>"minecraft:fall"</c>)?</summary>
    public static bool IsCause(GameEvent e, string cause)
    {
        ArgumentNullException.ThrowIfNull(e);
        var value = e.GetString("cause");
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return string.Equals(value, cause, StringComparison.OrdinalIgnoreCase)
               || value.EndsWith(":" + cause, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ apoio da percepção

    private static string? CountLabel(int count) => count switch
    {
        <= 0 => null,
        1 => "1",
        2 => "2",
        _ => "3+",
    };

    /// <summary>Fração → % para as faixas; 100% fica em "60-100" (e não em "100+").</summary>
    private static double Percent(double fraction) => Math.Clamp(fraction * 100, 0, 99.9);

    private static bool IsCreeper(ThreatSense? t) => t is not null && t.ShortType == "creeper";

    private static string? Situation(CompanionSense s)
    {
        if (s.Self.ShutDown)
        {
            return "estou desligado";
        }

        if (s.Owner is { Dead: true })
        {
            return "o dono morreu";
        }

        return s.Threat is { IsOwner: true } ? "quem bateu em mim foi o dono" : null;
    }
}

/// <summary>Nomes das características da percepção de combate (<see cref="MinecraftLearning.CombatPerception"/>).</summary>
public static class CombatFeatures
{
    /// <summary>Tipo da ameaça sem o namespace (<c>creeper</c>, <c>zombie</c>, <c>enderman</c>...).</summary>
    public const string ThreatType = "ameaca_tipo";

    /// <summary>Categoria da ameaça (<see cref="MobKinds"/>: hostil, provocavel...).</summary>
    public const string ThreatCategory = "ameaca_categoria";

    /// <summary>Distância da ameaça em faixas (0-2, 2-4, 4-8, 8-16, 16+).</summary>
    public const string ThreatDistance = "ameaca_distancia";

    /// <summary>Direção da ameaça (frente, atras).</summary>
    public const string ThreatDirection = "ameaca_direcao";

    /// <summary>Quantas ameaças por perto (1, 2, 3+).</summary>
    public const string ThreatCount = "ameacas";

    /// <summary>Em quem a ameaça mira (mim, dono, outro, ninguem).</summary>
    public const string ThreatAim = "ameaca_mira";

    /// <summary>Creeper chiando (só com creeper).</summary>
    public const string CreeperSwelling = "creeper_chiando";

    /// <summary>Provocável irritado (só com provocável).</summary>
    public const string ProvocableAngry = "provocavel_irritado";

    /// <summary>Minha vida em faixas (0-30, 30-60, 60-100).</summary>
    public const string MyHealth = "minha_vida";

    /// <summary>Levei golpe há pouco.</summary>
    public const string MeAttacked = "fui_atacado";

    /// <summary>Distância do dono em faixas (0-4, 4-8, 8-16, 16-24, 24+).</summary>
    public const string OwnerDistance = "dono_distancia";

    /// <summary>Vida do dono em faixas (0-30, 30-60, 60-100).</summary>
    public const string OwnerHealth = "dono_vida";

    /// <summary>O dono levou golpe há pouco.</summary>
    public const string OwnerAttacked = "dono_atacado";

    /// <summary>Estou na água.</summary>
    public const string InWater = "na_agua";

    /// <summary>Água a até ~8 blocos.</summary>
    public const string WaterNear = "agua_perto";

    /// <summary>Queda perigosa a 1–2 blocos.</summary>
    public const string DropNear = "queda_perto";

    /// <summary>Lava a até ~3 blocos.</summary>
    public const string LavaNear = "lava_perto";

    /// <summary>É noite.</summary>
    public const string Night = "noite";

    /// <summary>O que está na mão (espada, machado, arco, nada, outro).</summary>
    public const string Hand = "mao";

    /// <summary>Carrega escudo.</summary>
    public const string Shield = "escudo";

    /// <summary>Tem arco e flechas.</summary>
    public const string BowAndArrows = "arco_flechas";
}

/// <summary>Nomes das ações de combate (<see cref="MinecraftLearning.CompanionCombatActions"/>).</summary>
public static class CombatActions
{
    /// <summary>Ataca a ameaça (corpo a corpo).</summary>
    public const string Attack = "atacar";

    /// <summary>Foge para longe (~10 blocos), na direção do dono se der.</summary>
    public const string Flee = "fugir";

    /// <summary>Recua ~4 blocos.</summary>
    public const string Retreat = "recuar";

    /// <summary>Esquiva de lado (~2,5 blocos).</summary>
    public const string Dodge = "pular";

    /// <summary>Vai para a água mais perto.</summary>
    public const string GoToWater = "ir_para_agua";

    /// <summary>Para e se protege com o escudo, virado para a ameaça.</summary>
    public const string Block = "bloquear";

    /// <summary>Atira com o arco (só se o jogo declarar ataque à distância do companheiro).</summary>
    public const string Bow = "arco";

    /// <summary>Não faz nada (do núcleo; existe sempre).</summary>
    public const string Nothing = "nada";
}

/// <summary>Ids dos impactos padrão (<see cref="MinecraftLearning.CompanionImpacts"/>).</summary>
public static class CombatImpacts
{
    /// <summary>Eu levo dano (−1 por coração).</summary>
    public const string SelfHurt = "eu_ferido";

    /// <summary>O dono leva dano (−2 por coração).</summary>
    public const string OwnerHurt = "dono_ferido";

    /// <summary>Dou dano num hostil (+0,5 por coração).</summary>
    public const string HitHostile = "dano_em_hostil";

    /// <summary>Mato um hostil (+3).</summary>
    public const string KilledHostile = "matei_hostil";

    /// <summary>Bato num provocável (−1).</summary>
    public const string HitProvocable = "bati_em_provocavel";

    /// <summary>Um provocável passa a mirar em mim (−1).</summary>
    public const string ProvocableTargetsMe = "provocavel_mira_em_mim";

    /// <summary>Um provocável passa a mirar no dono (−1).</summary>
    public const string ProvocableTargetsOwner = "provocavel_mira_no_dono";

    /// <summary>Eu desligo (−10).</summary>
    public const string ShutDown = "desliguei";

    /// <summary>O dono morre (−15).</summary>
    public const string OwnerDied = "dono_morreu";

    /// <summary>Dono com vida &lt; 30% (−0,1/s, contínuo).</summary>
    public const string OwnerLowHealth = "dono_vida_baixa";

    /// <summary>Longe do dono, mais de 24 blocos (−0,05/s, contínuo).</summary>
    public const string FarFromOwner = "longe_do_dono";

    /// <summary>Caí mais de 3 blocos (−2).</summary>
    public const string Fell = "queda";

    /// <summary>Entrei em lava (−5 a cada dano de lava).</summary>
    public const string Lava = "lava";
}
