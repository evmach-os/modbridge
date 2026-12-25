using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Contrato de um script do ModBridge. Implemente só o que precisar (os métodos têm implementação padrão).
/// O host chama os métodos de um mesmo script sempre um de cada vez (nunca em paralelo).
/// <code>
/// public sealed class MeuScript : IModScript
/// {
///     public async Task OnTick(ScriptContext ctx)
///     {
///         if (ctx.Time.Every("andar", TimeSpan.FromSeconds(2)))
///             await ctx.Session.Player.SetMovementAsync(forward: 1, duration: TimeSpan.FromSeconds(1));
///     }
/// }
/// </code>
/// A classe precisa de um construtor público sem parâmetros. Estado que deve sobreviver ao hot reload vai em
/// <see cref="ScriptContext.State"/> (campos e estáticos são perdidos a cada recarga).
/// </summary>
public interface IModScript
{
    /// <summary>Chamado uma vez quando esta versão do script é carregada (inclusive após hot reload).</summary>
    Task OnStart(ScriptContext ctx) => Task.CompletedTask;

    /// <summary>Chamado a cada tick do host (padrão 50 ms). Ticks atrasados são agrupados, nunca empilhados.</summary>
    Task OnTick(ScriptContext ctx) => Task.CompletedTask;

    /// <summary>Chamado para cada evento da sessão (ver <see cref="EventTypes"/>).</summary>
    Task OnEvent(ScriptContext ctx, GameEvent e) => Task.CompletedTask;

    /// <summary>
    /// Chamado antes de descarregar esta versão (recarga, arquivo removido ou host encerrando — ver
    /// <see cref="ScriptContext.StopReason"/>). O token ainda não está cancelado aqui; o host cancela se o
    /// método passar do tempo limite.
    /// </summary>
    Task OnStop(ScriptContext ctx) => Task.CompletedTask;
}

/// <summary>Base opcional com métodos virtuais (alternativa a implementar <see cref="IModScript"/> direto).</summary>
public abstract class ModScript : IModScript
{
    /// <inheritdoc />
    public virtual Task OnStart(ScriptContext ctx) => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnTick(ScriptContext ctx) => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnEvent(ScriptContext ctx, GameEvent e) => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnStop(ScriptContext ctx) => Task.CompletedTask;
}

/// <summary>Por que uma versão de script está parando.</summary>
public enum ScriptStopReason
{
    /// <summary>Ainda rodando.</summary>
    None = 0,

    /// <summary>O arquivo mudou e uma versão nova vai entrar no lugar (estado é passado adiante).</summary>
    Reload = 1,

    /// <summary>O arquivo foi removido.</summary>
    Removed = 2,

    /// <summary>O host está encerrando (Ctrl+C, fim do <c>--once</c>).</summary>
    Shutdown = 3,
}
