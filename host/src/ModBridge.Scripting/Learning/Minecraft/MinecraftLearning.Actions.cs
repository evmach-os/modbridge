using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

// As ações de combate do parceiro e os executores (pelo CompanionApi do SDK). Cada executor só DISPARA o comando e
// volta (o tique não espera o parceiro chegar): o "Duration" de cada ação diz quanto tempo ela ocupa o corpo antes de
// outra decisão. Um "não" do jogo (desligado, sem permissão, alvo sumiu) vira log de depuração, não erro de script.
public static partial class MinecraftLearning
{
    /// <summary>Até onde "atacar" vale (blocos).</summary>
    public const double AttackRange = 16;

    /// <summary>A mais disto do dono (blocos), "atacar" só vale contra quem está atrás dele ou do parceiro.</summary>
    public const double FightLeash = 24;

    /// <summary>Faixa do "arco" (blocos): de perto demais não compensa; de longe demais erra.</summary>
    public const double BowMinRange = 5;

    /// <summary>Alcance máximo do "arco" (blocos).</summary>
    public const double BowMaxRange = 24;

    /// <summary>Até onde "bloquear" faz sentido (blocos).</summary>
    public const double BlockRange = 12;

    /// <summary>Quanto "fugir" anda (blocos).</summary>
    public const double FleeDistance = 10;

    /// <summary>Quanto "recuar" anda (blocos).</summary>
    public const double RetreatDistance = 4;

    /// <summary>Quanto "pular" (esquiva de lado) anda (blocos).</summary>
    public const double DodgeDistance = 2.5;

    private static ActionSet<CompanionSense> CreateCompanionCombatActions() =>
        ActionSet<CompanionSense>.Create()
            .Add(CombatActions.Attack, "ataca a ameaça corpo a corpo, com a melhor arma que tiver", a => a
                .When(s => s.CanAct && s.Threat is { CanBeAttacked: true, Distance: <= AttackRange } && !LeftBehind(s))
                .Cooldown(TimeSpan.FromMilliseconds(500))
                .Duration(TimeSpan.FromMilliseconds(1500))
                .Target(s => s.Threat?.Id)
                .Run(AttackAsync))
            .Add(CombatActions.Flee, "foge correndo para longe da ameaça (na direção do dono, se der)", a => a
                .When(s => s.CanAct && s.Threat is not null && s.Self.Position is not null)
                .Cooldown(TimeSpan.FromSeconds(1))
                .Duration(TimeSpan.FromMilliseconds(2500))
                .Target(s => s.Threat?.Id)
                .Run(FleeAsync))
            .Add(CombatActions.Retreat, "recua uns 4 blocos, para longe da ameaça", a => a
                .When(s => s.CanAct && s.Threat is { Distance: < 12 } && s.Self.Position is not null)
                .Cooldown(TimeSpan.FromMilliseconds(300))
                .Duration(TimeSpan.FromSeconds(1))
                .Target(s => s.Threat?.Id)
                .Run(RetreatAsync))
            .Add(CombatActions.Dodge, "pula de lado: sai da linha da ameaça (contra flechas, investidas e explosões)", a => a
                .When(s => s.CanAct && s.Threat is { Distance: < 16 } && s.Self.Position is not null)
                .Cooldown(TimeSpan.FromMilliseconds(1500))
                .Duration(TimeSpan.FromMilliseconds(800))
                .Target(s => s.Threat?.Id)
                .Run(DodgeAsync))
            .Add(CombatActions.GoToWater, "vai para a água mais perto (apaga o fogo; muitos monstros nadam mal)", a => a
                .When(s => s.CanAct && !s.Self.InWater && s.Self.WaterPosition is not null
                           && (s.Threat is not null || s.Self.InLava == true))
                .Cooldown(TimeSpan.FromSeconds(4))
                .Duration(TimeSpan.FromSeconds(3))
                .Target(s => s.Threat?.Id)
                .Run(GoToWaterAsync))
            .Add(CombatActions.Block, "para e se protege com o escudo, virado para a ameaça", a => a
                .When(s => s.CanAct && s.Self.HasShield && s.Threat is { Distance: <= BlockRange })
                .Cooldown(TimeSpan.FromMilliseconds(800))
                .Duration(TimeSpan.FromMilliseconds(1200))
                .Target(s => s.Threat?.Id)
                .Run(BlockAsync))
            .Add(CombatActions.Bow, "atira com o arco de longe", a => a
                .When(s => s.CanAct && s.Abilities.RangedAttack && s.Self.CanShoot
                           && s.Threat is { CanBeAttacked: true, Distance: >= BowMinRange and <= BowMaxRange })
                .Cooldown(TimeSpan.FromMilliseconds(1500))
                .Duration(TimeSpan.FromMilliseconds(1500))
                .Target(s => s.Threat?.Id)
                .Run(ShootAsync));

    /// <summary>O dono foi embora e a ameaça não está atrás de mim nem dele: não vale ficar para trás brigando.</summary>
    private static bool LeftBehind(CompanionSense s) =>
        s.Owner is { Dead: false } owner && owner.Distance > FightLeash
        && s.Threat is { AttackedUs: false, Aim: not (ThreatAims.Me or ThreatAims.Owner) };

    // ------------------------------------------------------------------ executores

    private static Task AttackAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Attack, async () =>
        {
            if (s.Threat is not { } threat)
            {
                return;
            }

            var companions = ctx.Session.Companions;
            // Com arco (ou nada) na mão e uma arma corpo a corpo na mochila: arma na mão antes da pancada.
            if (s.Self.Hand is not (CompanionHands.Sword or CompanionHands.Axe) && s.Self.MeleeWeapon is { } weapon
                && ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
            {
                await companions.EquipAsync(s.Self.Id, weapon, EquipSlots.Main, ct).ConfigureAwait(false);
                CompanionSensing.ForgetInventory(ctx, s.Self.Id);
            }

            await companions.AttackAsync(s.Self.Id, threat.Id, ct).ConfigureAwait(false);
        });

    private static Task FleeAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Flee, () =>
            ctx.Session.Companions.MoveToAsync(s.Self.Id, FleePoint(s), speed: 1.4, ct));

    private static Task RetreatAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Retreat, () =>
            ctx.Session.Companions.MoveToAsync(s.Self.Id, AwayPoint(s, RetreatDistance), speed: 1.1, ct));

    private static Task DodgeAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Dodge, () =>
            ctx.Session.Companions.MoveToAsync(s.Self.Id, SidePoint(s, DodgeDistance), speed: 1.3, ct));

    private static Task GoToWaterAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.GoToWater, async () =>
        {
            if (s.Self.WaterPosition is { } water)
            {
                await ctx.Session.Companions.MoveToAsync(s.Self.Id, water, speed: 1.3, ct).ConfigureAwait(false);
            }
        });

    private static Task BlockAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Block, async () =>
        {
            if (s.Threat is not { } threat)
            {
                return;
            }

            var companions = ctx.Session.Companions;
            if (!s.Self.ShieldInHand && s.Self.ShieldItem is { } shield
                && ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
            {
                await companions.EquipAsync(s.Self.Id, shield, EquipSlots.Off, ct).ConfigureAwait(false);
                CompanionSensing.ForgetInventory(ctx, s.Self.Id);
            }

            // O protocolo ainda não tem "erguer o escudo": parar e virar para a ameaça (o escudo protege pela frente).
            await companions.StopAsync(s.Self.Id, ct).ConfigureAwait(false);
            await companions.LookAtEntityAsync(s.Self.Id, threat.Id, ct).ConfigureAwait(false);
        });

    private static Task ShootAsync(ScriptContext ctx, CompanionSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Bow, async () =>
        {
            if (s.Threat is not { } threat)
            {
                return;
            }

            var companions = ctx.Session.Companions;
            if (s.Self.Hand != CompanionHands.Bow && s.Self.BowItem is { } bow)
            {
                await companions.EquipAsync(s.Self.Id, bow, EquipSlots.Main, ct).ConfigureAwait(false);
                CompanionSensing.ForgetInventory(ctx, s.Self.Id);
            }

            // Com a capacidade "ranged" do jogo, o attack com o arco na mão atira de onde está.
            await companions.AttackAsync(s.Self.Id, threat.Id, ct).ConfigureAwait(false);
        });

    private static async Task SafelyAsync(ScriptContext ctx, string action, Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"reflexo: \"{action}\" não foi aceito pelo jogo: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ geometria (plano horizontal; y = o do parceiro)

    /// <summary>
    /// Para onde "fugir": <see cref="FleeDistance"/> blocos para longe da ameaça — ou até o dono, se ele estiver do lado
    /// oposto ao da ameaça e a mais de 3 blocos.
    /// </summary>
    public static Vec3 FleePoint(CompanionSense s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var me = s.Self.Position ?? new Vec3(0, 0, 0);
        var (ax, az) = AwayDirection(s);
        if (s.Owner is { Position: { } owner, Distance: > 3 and < 32 })
        {
            var ox = owner.X - me.X;
            var oz = owner.Z - me.Z;
            var length = Math.Sqrt((ox * ox) + (oz * oz));
            if (length > 1e-6 && ((ox / length * ax) + (oz / length * az)) > 0.3)
            {
                return new Vec3(owner.X, me.Y, owner.Z);
            }
        }

        return new Vec3(me.X + (ax * FleeDistance), me.Y, me.Z + (az * FleeDistance));
    }

    /// <summary>Um ponto a <paramref name="distance"/> blocos, para longe da ameaça.</summary>
    public static Vec3 AwayPoint(CompanionSense s, double distance)
    {
        ArgumentNullException.ThrowIfNull(s);
        var me = s.Self.Position ?? new Vec3(0, 0, 0);
        var (ax, az) = AwayDirection(s);
        return new Vec3(me.X + (ax * distance), me.Y, me.Z + (az * distance));
    }

    /// <summary>
    /// Um ponto a <paramref name="distance"/> blocos de lado (perpendicular à linha da ameaça): o lado mais perto do
    /// dono; sem dono, a esquerda.
    /// </summary>
    public static Vec3 SidePoint(CompanionSense s, double distance)
    {
        ArgumentNullException.ThrowIfNull(s);
        var me = s.Self.Position ?? new Vec3(0, 0, 0);
        var (ax, az) = AwayDirection(s);
        var (lx, lz) = (-az, ax);
        if (s.Owner?.Position is { } owner)
        {
            var side = ((owner.X - me.X) * lx) + ((owner.Z - me.Z) * lz);
            if (side < 0)
            {
                (lx, lz) = (az, -ax);
            }
        }

        return new Vec3(me.X + (lx * distance), me.Y, me.Z + (lz * distance));
    }

    /// <summary>Direção (unitária, no plano) da ameaça para o parceiro; sem ameaça ou na mesma posição, para trás.</summary>
    private static (double X, double Z) AwayDirection(CompanionSense s)
    {
        var me = s.Self.Position;
        if (me is not null && s.Threat?.Position is { } threat)
        {
            var dx = me.X - threat.X;
            var dz = me.Z - threat.Z;
            var length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length > 1e-6)
            {
                return (dx / length, dz / length);
            }
        }

        // Para trás de quem olha para "yaw" (a frente do Minecraft é (−sen yaw, cos yaw)).
        var radians = s.Self.Yaw * Math.PI / 180.0;
        return (Math.Sin(radians), -Math.Cos(radians));
    }
}
