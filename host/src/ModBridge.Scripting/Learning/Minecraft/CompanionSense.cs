using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

/// <summary>
/// O que o parceiro (o companheiro do ModBridge no Minecraft) percebe num tique do reflexo: ele mesmo
/// (<see cref="Self"/>), o dono (<see cref="Owner"/>), a ameaça mais perto (<see cref="Threat"/>), o mundo
/// (<see cref="World"/>) e o que o jogo deixa ele fazer (<see cref="Abilities"/>). Montado por
/// <see cref="MinecraftLearning.CombatPerception"/> (leitura do jogo com cache) ou por
/// <see cref="CompanionSensing.Build"/> (dados prontos, ex.: testes).
/// <code>
/// r.Force("fugir").When(s => s.Self.HealthPct &lt; 0.15);
/// r.Forbid("atacar").When(s => s.Threat?.IsOwner == true);
/// r.Action("chamar_dono", "pede ajuda ao dono").When(s => s.Owner is { Distance: > 8 });
/// </code>
/// </summary>
public sealed record CompanionSense
{
    /// <summary>O parceiro (quem age).</summary>
    public required SelfSense Self { get; init; }

    /// <summary>O dono (nulo = não está na sessão).</summary>
    public OwnerSense? Owner { get; init; }

    /// <summary>A ameaça escolhida (a mais urgente: quem bateu, creeper chiando, a mais perto); nulo = nenhuma.</summary>
    public ThreatSense? Threat { get; init; }

    /// <summary>Quantas ameaças por perto (inclui a <see cref="Threat"/>).</summary>
    public int ThreatCount { get; init; }

    /// <summary>O mundo (noite...).</summary>
    public required WorldSense World { get; init; }

    /// <summary>Outros parceiros do mesmo dono (aliados, <c>Who.Ally</c>).</summary>
    public IReadOnlyList<string> Allies { get; init; } = [];

    /// <summary>O que o jogo deixa o parceiro fazer (capacidades da sessão).</summary>
    public CompanionAbilities Abilities { get; init; } = CompanionAbilities.Default;

    /// <summary>Quando foi percebido.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>O parceiro pode agir agora (ligado)? Desligado, o jogo recusa qualquer ação.</summary>
    public bool CanAct => !Self.ShutDown;
}

/// <summary>O parceiro (quem age).</summary>
public sealed record SelfSense
{
    /// <summary>ID da entidade.</summary>
    public required string Id { get; init; }

    /// <summary>Nome exibido.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Vida de 0 a 1.</summary>
    public double HealthPct { get; init; } = 1;

    /// <summary>Desligado (vida 0: sentado, apagado, qualquer ação dá "desligado")?</summary>
    public bool ShutDown { get; init; }

    /// <summary>Onde está.</summary>
    public Vec3? Position { get; init; }

    /// <summary>Para onde o corpo aponta (graus do Minecraft: 0 = sul/+Z, 90 = oeste/−X).</summary>
    public double Yaw { get; init; }

    /// <summary>Dentro da água agora?</summary>
    public bool InWater { get; init; }

    /// <summary>Dentro da lava agora (nulo = o jogo não informa)?</summary>
    public bool? InLava { get; init; }

    /// <summary>Água a até ~8 blocos (nulo = o jogo não informa)?</summary>
    public bool? WaterNear { get; init; }

    /// <summary>O bloco de água mais perto (para "ir_para_agua"), se houver.</summary>
    public Vec3? WaterPosition { get; init; }

    /// <summary>Queda perigosa (4+ blocos) a 1–2 blocos (nulo = o jogo não informa)?</summary>
    public bool? DropNear { get; init; }

    /// <summary>Lava a até ~3 blocos (nulo = o jogo não informa)?</summary>
    public bool? LavaNear { get; init; }

    /// <summary>O que está na mão principal: <see cref="CompanionHands"/> (espada, machado, arco, nada, outro).</summary>
    public string Hand { get; init; } = CompanionHands.Empty;

    /// <summary>Carrega um escudo (na mão secundária ou na mochila)?</summary>
    public bool HasShield { get; init; }

    /// <summary>O escudo já está na mão secundária?</summary>
    public bool ShieldInHand { get; init; }

    /// <summary>ID do escudo que carrega (para equipar), se houver.</summary>
    public string? ShieldItem { get; init; }

    /// <summary>Carrega um arco (ou besta)?</summary>
    public bool HasBow { get; init; }

    /// <summary>ID do arco que carrega (para equipar), se houver.</summary>
    public string? BowItem { get; init; }

    /// <summary>Quantas flechas carrega.</summary>
    public int Arrows { get; init; }

    /// <summary>A melhor arma corpo a corpo que carrega (espada &gt; machado &gt; outra), para voltar a ela; nulo = nenhuma.</summary>
    public string? MeleeWeapon { get; init; }

    /// <summary>Levou dano há pouco (últimos ~5 s)?</summary>
    public bool AttackedRecently { get; init; }

    /// <summary>Quem bateu por último (nos últimos ~8 s), se o jogo informou.</summary>
    public string? LastAttackerId { get; init; }

    /// <summary>Tem arco e flechas (pode usar a ação "arco", se o jogo deixar)?</summary>
    public bool CanShoot => HasBow && Arrows > 0;
}

/// <summary>O dono do parceiro.</summary>
public sealed record OwnerSense
{
    /// <summary>ID do jogador.</summary>
    public required string Id { get; init; }

    /// <summary>Nome no jogo.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Distância até o parceiro (blocos/m; infinito se faltar posição).</summary>
    public double Distance { get; init; } = double.PositiveInfinity;

    /// <summary>Vida de 0 a 1.</summary>
    public double HealthPct { get; init; } = 1;

    /// <summary>Onde está.</summary>
    public Vec3? Position { get; init; }

    /// <summary>Levou dano há pouco (últimos ~5 s)?</summary>
    public bool AttackedRecently { get; init; }

    /// <summary>Quem bateu nele por último (nos últimos ~8 s), se o jogo informou.</summary>
    public string? LastAttackerId { get; init; }

    /// <summary>Morto (tela de morte)?</summary>
    public bool Dead { get; init; }
}

/// <summary>A ameaça escolhida pela percepção.</summary>
public sealed record ThreatSense
{
    /// <summary>ID da entidade.</summary>
    public required string Id { get; init; }

    /// <summary>Tipo do jogo (ex.: <c>minecraft:creeper</c>).</summary>
    public required string Type { get; init; }

    /// <summary>Nome exibido.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Categoria (<see cref="MobKinds"/>: hostil, provocavel, passivo, jogador, parceiro).</summary>
    public required string Category { get; init; }

    /// <summary>Distância até o parceiro (blocos/m).</summary>
    public double Distance { get; init; }

    /// <summary>Está atrás do parceiro (fora do campo de visão da frente)?</summary>
    public bool Behind { get; init; }

    /// <summary>Onde está.</summary>
    public Vec3? Position { get; init; }

    /// <summary>ID do alvo dela (vazio = nenhum), pelo estado e pelo evento <c>entity.target_changed</c>.</summary>
    public string? TargetId { get; init; }

    /// <summary>Em quem ela mira: <see cref="ThreatAims"/> (mim, dono, outro, ninguem).</summary>
    public string Aim { get; init; } = ThreatAims.Nobody;

    /// <summary>Creeper chiando (vai explodir)?</summary>
    public bool Swelling { get; init; }

    /// <summary>Irritada (provocável bravo, enderman "assustador", ou com alvo)?</summary>
    public bool Angry { get; init; }

    /// <summary>Bateu no parceiro ou no dono há pouco?</summary>
    public bool AttackedUs { get; init; }

    /// <summary>É o próprio dono (bateu no parceiro)?</summary>
    public bool IsOwner { get; init; }

    /// <summary>É um jogador?</summary>
    public bool IsPlayer { get; init; }

    /// <summary>Tipo sem o namespace do Minecraft (<c>creeper</c>); é o valor da característica <c>ameaca_tipo</c>.</summary>
    public string ShortType => MobKinds.ShortName(Type);

    /// <summary>Direção: <see cref="ThreatDirections.Front"/> ou <see cref="ThreatDirections.Behind"/>.</summary>
    public string Direction => Behind ? ThreatDirections.Behind : ThreatDirections.Front;

    /// <summary>Mira no parceiro?</summary>
    public bool TargetsMe => Aim == ThreatAims.Me;

    /// <summary>Mira no dono?</summary>
    public bool TargetsOwner => Aim == ThreatAims.Owner;

    /// <summary>Dá para atacar sem culpa (não é o dono, jogador nem outro parceiro)?</summary>
    public bool CanBeAttacked => !IsOwner && !IsPlayer && Category != MobKinds.Parceiro && Category != MobKinds.Jogador;
}

/// <summary>O mundo, do ponto de vista do reflexo.</summary>
public sealed record WorldSense
{
    /// <summary>É noite (de ~13 000 a ~23 000 ticks do dia)?</summary>
    public bool IsNight { get; init; }

    /// <summary>Hora do dia (ms desde o amanhecer), se o jogo informou.</summary>
    public long? TimeOfDayMs { get; init; }
}

/// <summary>O que o jogo deixa o parceiro fazer (pelas capacidades da sessão).</summary>
public sealed record CompanionAbilities
{
    /// <summary>Sem nada a mais: ataque corpo a corpo, andar, olhar e equipar.</summary>
    public static CompanionAbilities Default { get; } = new();

    /// <summary>
    /// Ataque à distância do companheiro: com arco na mão, o <c>attack</c> atira. O jogo declara com o parâmetro
    /// <c>ranged</c> (bool) da capacidade <c>companion.control</c>. Sem isso, a ação "arco" fica fora da lista (com o
    /// arco na mão o companheiro só daria pancada).
    /// </summary>
    public bool RangedAttack { get; init; }

    /// <summary>Lê as capacidades da sessão.</summary>
    public static CompanionAbilities From(CapabilitySet capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var ranged = capabilities.GetParam(CapabilityNames.CompanionControl, "ranged")?.AsBool() == true;
        return ranged ? new CompanionAbilities { RangedAttack = true } : Default;
    }
}

/// <summary>Valores de <see cref="SelfSense.Hand"/> (característica <c>mao</c>).</summary>
public static class CompanionHands
{
    /// <summary>Espada.</summary>
    public const string Sword = "espada";

    /// <summary>Machado.</summary>
    public const string Axe = "machado";

    /// <summary>Arco ou besta.</summary>
    public const string Bow = "arco";

    /// <summary>Mão vazia.</summary>
    public const string Empty = "nada";

    /// <summary>Outra coisa (ferramenta, bloco, comida...).</summary>
    public const string Other = "outro";
}

/// <summary>Valores de <see cref="ThreatSense.Aim"/> (característica <c>ameaca_mira</c>).</summary>
public static class ThreatAims
{
    /// <summary>Mira no parceiro.</summary>
    public const string Me = "mim";

    /// <summary>Mira no dono.</summary>
    public const string Owner = "dono";

    /// <summary>Mira em outra entidade.</summary>
    public const string Other = "outro";

    /// <summary>Sem alvo.</summary>
    public const string Nobody = "ninguem";
}

/// <summary>Valores de <see cref="ThreatSense.Direction"/> (característica <c>ameaca_direcao</c>).</summary>
public static class ThreatDirections
{
    /// <summary>Na frente do parceiro.</summary>
    public const string Front = "frente";

    /// <summary>Atrás do parceiro.</summary>
    public const string Behind = "atras";
}
