using ModBridge.Protocol.V1;
using ModBridge.Sdk;

// Os nomes de até a v0.9, quando o aprendizado do parceiro era de um jogo só. Ficam para os projetos já feitos continuarem compilando: é o único
// lugar do programa em que o nome de um jogo ainda aparece por causa deles.
namespace ModBridge.Scripting.Minecraft;

/// <summary>O nome antigo de <see cref="CompanionReflex"/>.</summary>
public abstract class MinecraftCompanionReflex : CompanionReflex;

/// <summary>O nome antigo de <see cref="CompanionLearning"/>.</summary>
public static class MinecraftLearning
{
#pragma warning disable CS1591 // cada um é o de mesmo nome em CompanionLearning
    public const double AttackRange = CompanionLearning.AttackRange;
    public const double FightLeash = CompanionLearning.FightLeash;
    public const double BowMinRange = CompanionLearning.BowMinRange;
    public const double BowMaxRange = CompanionLearning.BowMaxRange;
    public const double BlockRange = CompanionLearning.BlockRange;
    public const double FleeDistance = CompanionLearning.FleeDistance;
    public const double RetreatDistance = CompanionLearning.RetreatDistance;
    public const double DodgeDistance = CompanionLearning.DodgeDistance;
    public const double CriticalHealth = CompanionLearning.CriticalHealth;

    public static double[] ThreatDistanceEdges => CompanionLearning.ThreatDistanceEdges;

    public static double[] HealthEdges => CompanionLearning.HealthEdges;

    public static double[] OwnerDistanceEdges => CompanionLearning.OwnerDistanceEdges;

    public static Perception<CompanionSense> CombatPerception => CompanionLearning.CombatPerception;

    public static ActionSet<CompanionSense> CompanionCombatActions => CompanionLearning.CompanionCombatActions;

    public static ImpactSet CompanionImpacts => CompanionLearning.CompanionImpacts;

    public static Perception<CompanionSense> CreateCombatPerception(Func<ScriptContext, string?>? companionId = null, Func<ScriptContext, string?>? ownerId = null) =>
        CompanionLearning.CreateCombatPerception(companionId, ownerId);

    public static bool IsCritical(CompanionSense s) => CompanionLearning.IsCritical(s);

    public static IEnumerable<string?> Involved(CompanionSense s) => CompanionLearning.Involved(s);

    public static ReflexBuilder<CompanionSense> UseDefaults(ReflexBuilder<CompanionSense> r) => CompanionLearning.UseDefaults(r);

    public static bool IsCause(GameEvent e, string cause) => CompanionLearning.IsCause(e, cause);

    public static Vec3 FleePoint(CompanionSense s) => CompanionLearning.FleePoint(s);

    public static Vec3 AwayPoint(CompanionSense s, double distance) => CompanionLearning.AwayPoint(s, distance);

    public static Vec3 SidePoint(CompanionSense s, double distance) => CompanionLearning.SidePoint(s, distance);
#pragma warning restore CS1591
}
