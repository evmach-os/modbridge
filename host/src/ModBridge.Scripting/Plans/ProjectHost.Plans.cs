namespace ModBridge.Scripting;

/// <summary>Planos (<c>ctx.Plans</c>, NIVEL-4-E-PLANOS §9.1): um controlador por versão; histórico e receitas JSON no host.</summary>
public sealed partial class ProjectHost
{
    private PlanHistoryStore? _planHistory;
    private PlanRecipeFolder? _planRecipes;
    private ProjectNow? _now;

    /// <summary>O que o personagem do projeto diz que está fazendo agora (<see cref="ScriptContext.ShowNow"/>); nulo = nada.</summary>
    public ProjectNow? Now => Volatile.Read(ref _now);

    void IScriptEnvironment.ShowNow(ProjectNow? now) => Volatile.Write(ref _now, now);

    /// <summary>
    /// A aba "Planos" ao vivo (RPCs <c>plans/*</c>): planos ativos da versão rodando, cancelar, receitas em código e JSON,
    /// histórico e reflexões do disco. Sem versão rodando, só o que está gravado.
    /// </summary>
    public PlanCenter Plans => new(() => Volatile.Read(ref _current)?.Plans, PlanHistoryStore.FolderFor(_stateDirectory), PlanRecipes);

    /// <summary>Histórico em disco (<c>&lt;estado&gt;/planos/historico.jsonl</c>), o mesmo durante as recargas.</summary>
    private PlanHistoryStore PlanHistory =>
        LazyInitializer.EnsureInitialized(
            ref _planHistory,
            () => new PlanHistoryStore(PlanHistoryStore.FolderFor(_stateDirectory), PlanHistoryStore.DefaultLimit, _log.ForCategory("planos")));

    /// <summary>Receitas JSON (<c>Planos/</c> do projeto ou do nativo vinculado), relidas quando mudam.</summary>
    private PlanRecipeFolder PlanRecipes =>
        LazyInitializer.EnsureInitialized(ref _planRecipes, () => PlanRecipeFolder.For(Project, _log.ForCategory("planos")));

    /// <summary>Controlador de planos de uma versão nova.</summary>
    private PlanController NewPlanController() => new(_log.ForCategory("planos"), PlanHistory, PlanRecipes);
}
