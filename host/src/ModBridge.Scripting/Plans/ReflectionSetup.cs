namespace ModBridge.Scripting;

/// <summary>
/// Liga e desliga o nível 4 de um cérebro (chamado pelo <see cref="BrainRunner"/> depois do <c>OnStartAsync</c> e antes
/// do <c>OnStopAsync</c>). O motor assina <c>ctx.Plans.Changed</c> e vira o <see cref="PlanController.Reflector"/> da
/// versão (as falhas de passo chegam por ele). Um cérebro com <c>Reflection</c> por projeto: um segundo fica sem o nível
/// 4 (com um aviso), senão o mesmo agente teria reflexões em dobro.
/// </summary>
internal static class ReflectionSetup
{
    /// <summary>Liga (nulo = o cérebro não tem <c>Reflection</c>, ou não há planos). Nunca lança.</summary>
    public static ReflectionEngine? Start(
        ProjectHost host,
        ProjectComponent component,
        ScriptContext ctx,
        IBrainDriver driver,
        string brain,
        string? brainProfile,
        IScriptLog log)
    {
        ReflectionOptions? options;
        try
        {
            options = driver.GetReflection();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            component.ReportError($"cérebro '{brain}': Reflection", ex);
            return null;
        }

        if (options is null)
        {
            return null;
        }

        try
        {
            var plans = ctx.Plans;
            var controller = ControllerOf(ctx);
            if (controller is null || controller.IsClosed)
            {
                log.Warn($"cérebro '{brain}': Reflection ligado, mas esta versão não tem planos (ctx.Plans); o nível 4 fica desligado.");
                return null;
            }

            if (controller.Reflector is not null)
            {
                // Dois motores olhando os mesmos agentes refletiriam em dobro.
                log.Warn($"cérebro '{brain}': outro cérebro já tem o nível 4 nesta versão; este fica sem (um Reflection por projeto).");
                return null;
            }

            var reflexes = ctx.Reflexes;
            var engine = new ReflectionEngine(options, new ReflectionHost
            {
                Plans = plans,
                Controller = controller,
                Ai = () => ctx.AiEnvironment,
                Log = log,
                Brain = brain,
                Profile = string.IsNullOrWhiteSpace(options.Profile) ? brainProfile : options.Profile.Trim(),
                SystemPrompt = driver.GetSystemPrompt,
                Describe = () => driver.DescribeForReflection(ctx),
                SayAsync = driver.HandlesReflectionSpeech ? (speech, ct) => driver.ReflectionSaidAsync(speech, ctx, ct) : null,
                Memory = name => ctx.Memory(name, global: true),
                ReflexActive = () => reflexes.IsActive(),
                ReflexNames = () => reflexes.Names,
                Learning = () => host.Learning,
                StateDirectory = StateDirectoryOf(host),
            });

            controller.Reflector = engine;
            engine.Start();
            log.Debug($"cérebro '{brain}': nível 4 (refletir) ligado.");
            return engine;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warn($"cérebro '{brain}': não deu para ligar o nível 4 ({ex.Message}).");
            return null;
        }
    }

    /// <summary>Desliga: solta o <see cref="PlanController.Reflector"/> (se é este) e para o motor. Nunca lança.</summary>
    public static async Task StopAsync(ReflectionEngine engine)
    {
        try
        {
            if (engine.Controller is { } controller && ReferenceEquals(controller.Reflector, engine))
            {
                controller.Reflector = null;
            }

            await engine.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A parada segue de qualquer jeito.
        }
    }

    /// <summary>O controlador dos planos da versão do contexto.</summary>
    private static PlanController? ControllerOf(ScriptContext ctx) => ctx.PlansController;

    /// <summary>A pasta de estado do projeto (a mesma do histórico dos planos: <c>&lt;estado&gt;/planos</c>).</summary>
    internal static string? StateDirectoryOf(ProjectHost host)
    {
        try
        {
            if (Path.GetDirectoryName(host.Plans.Folder) is { Length: > 0 } state)
            {
                return state;
            }

            return host.Project.StateDirectory;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
