using System.Runtime.CompilerServices;
using ModBridge.Ai;

namespace ModBridge.Scripting;

/// <summary>
/// Reflexo: o componente de aprendizado do projeto (nível 1 dos três níveis; pasta <c>Reflexos/</c>). Age a cada tique
/// (padrão 150 ms), com ou sem IA, e aprende pesos por característica × ação com crédito causal. O nome é a chave do
/// aprendizado gravado (<c>.state/aprendizado/&lt;nome&gt;/</c>).
/// <code>
/// [Reflex("parceiro-combate", TickMs = 150)]
/// public sealed class CombatReflex : ReflexBrain&lt;CombatSense&gt; { protected override void Configure(...) { ... } }
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ReflexAttribute(string name) : Attribute
{
    /// <summary>Nome único do reflexo no projeto (Studio, log e a pasta do aprendizado).</summary>
    public string Name { get; } = name ?? string.Empty;

    /// <summary>Ritmo do tique em ms (padrão 150; aceito de 20 a 10 000).</summary>
    public int TickMs { get; init; } = 150;

    /// <summary>Tarefa no motor (nível 2); padrão <c>"&lt;jogo&gt;/&lt;projeto ou nativo&gt;/&lt;nome&gt;"</c>.</summary>
    public string? Task { get; init; }
}

/// <summary>
/// Base de um reflexo: <see cref="Configure"/> declara tudo (percepção, ações, impactos, bom senso, travas e o nível 2)
/// e o motor do aprendizado faz o resto. Roda uma vez ao começar (e a cada recarga); o que ele declara vira dados (é o
/// que o Studio mostra e edita). <typeparamref name="TSense"/> é o que a percepção lê do jogo a cada tique.
/// </summary>
/// <typeparam name="TSense">O que foi percebido num tique (uma classe sua ou do pacote do jogo).</typeparam>
public abstract class ReflexBrain<TSense> : IReflexDriver
    where TSense : class
{
    /// <summary>Declara o reflexo.</summary>
    protected abstract void Configure(ReflexBuilder<TSense> r, ScriptContext ctx);

    ReflexDefinition IReflexDriver.Build(ScriptContext ctx)
    {
        var builder = new ReflexBuilder<TSense>();
        Configure(builder, ctx);
        return builder.Build();
    }
}

/// <summary>Quem, num evento (para os impactos): eu, o dono, um aliado, um jogador, outra entidade ou qualquer um.</summary>
public enum Who
{
    /// <summary>Qualquer um.</summary>
    Any,

    /// <summary>Quem age (<c>Subject</c> da percepção).</summary>
    Self,

    /// <summary>O dono (<c>Owner</c> da percepção).</summary>
    Owner,

    /// <summary>Um aliado (<c>Allies</c> da percepção).</summary>
    Ally,

    /// <summary>Um jogador (que não seja o dono).</summary>
    Player,

    /// <summary>Qualquer outra entidade.</summary>
    Other,
}

/// <summary>
/// Os reflexos do projeto (<c>ctx.Reflexes</c>): recompensa manual, se algum está agindo, ligar/desligar, modo treino,
/// zerar e ponto de restauração.
/// </summary>
public interface IReflexes
{
    /// <summary>Impacto manual (+ bom, − ruim) com crédito para as decisões abertas; <paramref name="entityId"/> = crédito causal.</summary>
    void Reward(string reflex, double value, string reason, string? entityId = null);

    /// <summary>Algum reflexo (ou esse) está agindo agora (uma ação ≠ "nada", e alguns segundos de calma depois)?</summary>
    bool IsActive(string? reflex = null);

    /// <summary>Liga o reflexo.</summary>
    void Start(string reflex);

    /// <summary>Desliga o reflexo (o aprendizado fica).</summary>
    void Stop(string reflex);

    /// <summary>Modo treino (explora mais, nunca em perigo crítico); grava no manifesto (seção <c>"learning"</c>).</summary>
    void Training(string reflex, bool on);

    /// <summary>Zera o aprendizado (pesos, histórico, estatísticas); com <paramref name="includeMotor"/>, também a tarefa no motor.</summary>
    void Reset(string reflex, bool includeMotor = false);

    /// <summary>Cria um ponto de restauração; devolve o id.</summary>
    Task<string> SnapshotAsync(string reflex, string label, CancellationToken ct = default);
}

/// <summary>
/// De onde vem o nível 2 (<see cref="IReflexChooser"/>): uma fábrica a partir do ambiente de IA do host — o mesmo que os
/// cérebros usam. Quem implementa o <c>MotorReflexChooser</c> registra a fábrica (<see cref="Register"/>); ela devolve
/// nulo com a IA desligada. Uma instância por ambiente de IA.
/// </summary>
public static class ReflexChoosers
{
    private static readonly ConditionalWeakTable<AiEnvironment, Holder> s_cache = new();
    private static Func<AiEnvironment, IReflexChooser?>? s_factory;

    /// <summary>Registra (ou troca; nulo = remove) a fábrica do nível 2.</summary>
    public static void Register(Func<AiEnvironment, IReflexChooser?>? factory)
    {
        Volatile.Write(ref s_factory, factory);
        s_cache.Clear();
    }

    /// <summary>O chooser do ambiente de IA (nulo = sem nível 2).</summary>
    public static IReflexChooser? For(AiEnvironment? environment)
    {
        var factory = Volatile.Read(ref s_factory);
        if (environment is null || factory is null)
        {
            return null;
        }

        return s_cache.GetValue(environment, env =>
        {
            try
            {
                return new Holder(factory(env));
            }
            catch (Exception)
            {
                return new Holder(null);
            }
        }).Chooser;
    }

    private sealed class Holder(IReflexChooser? chooser)
    {
        public IReflexChooser? Chooser { get; } = chooser;
    }
}

/// <summary>
/// Ponte entre o runner (contexto padrão) e o reflexo do script, implementada explicitamente por
/// <see cref="ReflexBrain{TSense}"/>: devolve a declaração já apagada de tipos (delegados sobre <see cref="object"/>).
/// </summary>
internal interface IReflexDriver
{
    /// <summary>Roda o <c>Configure</c> e devolve a declaração.</summary>
    ReflexDefinition Build(ScriptContext ctx);
}
