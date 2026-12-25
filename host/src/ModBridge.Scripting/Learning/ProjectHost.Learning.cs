using System.Reflection;
using System.Text;

namespace ModBridge.Scripting;

/// <summary>Reflexos (<c>[Reflex]</c>, pasta <c>Reflexos/</c>): descoberta na carga, nível 2 e o painel "Aprendizado".</summary>
public sealed partial class ProjectHost
{
    /// <summary>
    /// O painel "Aprendizado" ao vivo (APRENDIZADO-3-NIVEIS §9.3): reflexos, decisões, pesos, impactos, bom senso,
    /// curva, pontos de restauração, exportar/importar, reprocessar e zerar. Nulo antes de iniciar e depois de descartar.
    /// </summary>
    public LearningCenter? Learning =>
        _memory.Learning is { } memory ? new LearningCenter(memory, () => Volatile.Read(ref _current)?.Reflexes, owned: false) : null;

    /// <summary>Reflexos (<c>[Reflex]</c>) da versão rodando agora (vazio se nenhuma).</summary>
    public IReadOnlyList<string> ListReflexes() => Volatile.Read(ref _current)?.Reflexes.Names ?? [];

    /// <summary>Tarefa padrão de um reflexo no motor: <c>&lt;jogo&gt;/&lt;projeto ou nativo&gt;/&lt;reflexo&gt;</c>.</summary>
    internal string DefaultReflexTask(string reflex) =>
        $"{Slug(Session.Game, "jogo")}/{Slug(Project.NativeRef ?? Project.Manifest.Name, "projeto")}/{reflex}";

    /// <summary>
    /// O nível 2: pelo mesmo caminho dos cérebros (o ambiente de IA do contexto → <see cref="ReflexChoosers"/>), ou o de
    /// <see cref="ProjectHostOptions.ReflexChooser"/>. Nulo = só o nível 1.
    /// </summary>
    internal IReflexChooser? ResolveReflexChooser(ScriptContext ctx)
    {
        if (_options.ReflexChooser is { } chooser)
        {
            return chooser;
        }

        try
        {
            return ReflexChoosers.For(ctx.AiEnvironment);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Debug($"reflexos: sem nível 2 ({ex.Message}).");
            return null;
        }
    }

    // ------------------------------------------------------------------ carga e descoberta

    /// <summary>
    /// Reconhece um reflexo (classe que deriva de <see cref="ReflexBrain{TSense}"/>, com <c>[Reflex("nome")]</c>) e põe o
    /// <see cref="ReflexSpec"/> no plano (cria o plano se a classe não é outro componente). Avisos MB0006 (ignorada);
    /// erros MB0100 (sem construtor público sem parâmetros) e MB0102 (nome vazio).
    /// </summary>
    private static ComponentPlan? ClassifyReflex(
        Type type,
        ComponentPlan? plan,
        IReadOnlyDictionary<string, ScriptTypeLocation> locations,
        List<ScriptDiagnostic> diagnostics,
        ref int errors)
    {
        if (!type.IsClass)
        {
            return plan;
        }

        var isReflex = typeof(IReflexDriver).IsAssignableFrom(type);
        var attribute = type.GetCustomAttribute<ReflexAttribute>(inherit: false);
        if (!isReflex && attribute is null)
        {
            return plan;
        }

        var key = type.FullName ?? type.Name;
        locations.TryGetValue(key, out var location);
        if (!isReflex)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} tem [Reflex] mas não deriva de ReflexBrain<T>: ignorada", location));
            return plan;
        }

        if (type.IsAbstract || type.ContainsGenericParameters)
        {
            if (plan is null)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Info, "MB0006",
                    $"{type.Name} é abstrata ou genérica: o runtime ignora (use como base de outras classes)", location));
            }

            return plan;
        }

        if (!type.IsVisible)
        {
            if (plan is null)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                    $"{type.Name} não é pública: o runtime ignora (declare como public)", location));
            }

            return plan;
        }

        if (attribute is null)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} deriva de ReflexBrain<T> mas não tem [Reflex(\"nome\")]: ignorada como reflexo", location));
            return plan;
        }

        if (string.IsNullOrWhiteSpace(attribute.Name))
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0102", $"{type.Name}: [Reflex] com nome vazio", location));
            errors++;
            return plan;
        }

        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            if (plan is null)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0100",
                    $"{type.Name} precisa de um construtor público sem parâmetros", location));
                errors++;
            }

            return plan;
        }

        var spec = new ReflexSpec
        {
            Name = attribute.Name.Trim(),
            TypeName = key,
            File = location?.FilePath ?? string.Empty,
            TickMs = Math.Clamp(attribute.TickMs, ReflexSpec.MinTickMs, ReflexSpec.MaxTickMs),
            Task = string.IsNullOrWhiteSpace(attribute.Task) ? null : attribute.Task.Trim(),
        };

        plan ??= new ComponentPlan
        {
            Type = type,
            Key = key,
            DisplayName = type.Name,
            File = location?.FilePath ?? string.Empty,
            Location = location,
        };
        plan.Reflex = spec;
        return plan;
    }

    /// <summary>MB0005: dois reflexos com o mesmo nome (sem diferenciar maiúsculas: o nome é a chave do aprendizado gravado).</summary>
    private static void CheckDuplicateReflexes(List<ComponentPlan> plans, List<ScriptDiagnostic> diagnostics, ref int errors)
    {
        foreach (var group in plans
                     .Where(p => p.Reflex is not null)
                     .GroupBy(p => p.Reflex!.Name, StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            foreach (var duplicate in group.Skip(1))
            {
                diagnostics.Add(Diagnostic(
                    ScriptDiagnosticSeverity.Error,
                    "MB0005",
                    $"dois reflexos com o nome '{group.Key}': {string.Join(", ", group.Select(p => p.Key))}",
                    duplicate.Location));
                errors++;
            }
        }
    }

    /// <summary>Componentes-reflexo de um plano (para <see cref="Components"/>).</summary>
    private static void AddReflexInfo(ComponentPlan plan, List<ProjectComponentInfo> infos)
    {
        if (plan.Reflex is { } reflex)
        {
            infos.Add(new ProjectComponentInfo(ProjectComponentKinds.Reflex, reflex.Name, plan.Key, plan.File, null));
        }
    }

    /// <summary>Controlador de reflexos de uma versão nova (com o aprendizado do host).</summary>
    private ReflexController NewReflexController() =>
        new(_log.ForCategory("reflexos"), projectMode: true, _memory.Learning);

    private static string Slug(string? text, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var ch in (text ?? string.Empty).Trim().ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-');
        }

        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? fallback : slug;
    }
}
