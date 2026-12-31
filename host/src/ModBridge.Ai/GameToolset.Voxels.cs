using System.Globalization;
using System.Text.Json.Serialization;
using ModBridge.Sdk;
using ModBridge.Voxels;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.8: as ferramentas de mundo do parceiro, FEITAS PELO HOST (<see cref="VoxelWorker"/>) com as primitivas do
/// jogo — ler blocos, quebrar um bloco, pôr um bloco, andar por pontos. O jogo não decide mais onde cavar nem qual
/// bloco: <c>minerar</c>, <c>obter</c>, <c>procurar</c>, <c>cavar_escada</c>, <c>cavar_tunel</c>, <c>quebrar_bloco</c>
/// e <c>vir_ate</c>. Começam um trabalho em segundo plano (<see cref="VoxelJobs"/>; um por parceiro, o novo cancela o
/// anterior) e voltam <c>"ok: ..."</c>; o fim chega como evento <c>host.work_finished</c> na memória
/// (os hosts de script entregam o evento: <see cref="VoxelJobs.Subscribe"/>). "pedra" é pedra e pedregulho — o vocabulário é do host
/// (<see cref="VoxelGame.Vocabulary"/>), não do mod.
/// </summary>
public sealed partial class GameToolset
{
    /// <summary>Mais itens que <c>minerar</c>/<c>obter</c> pedem de uma vez (o modelo às vezes pede centenas).</summary>
    internal const int MaxMineCount = 64;

    /// <summary>Profundidade máxima de <c>cavar_escada</c>, em blocos.</summary>
    internal const int MaxStaircaseDepth = 64;

    /// <summary>Comprimento máximo de <c>cavar_tunel</c>, em blocos.</summary>
    internal const int MaxTunnelLength = 64;

    /// <summary>Raio máximo de <c>procurar</c>, em blocos.</summary>
    internal const int MaxExploreDistance = 64;

    private void AddCompanionWorldTools(string id)
    {
        var s = _session;
        var game = VoxelGame.For(s);
        var words = string.Join(", ", game.Vocabulary.Labels().Take(16));
        Define<MineArgs>(
            "minerar",
            CapabilityNames.CompanionDig,
            "Junta blocos como um jogador: primeiro o que está à vista (o mais perto, seguindo o veio); se não houver, cava "
            + "procurando — túnel para a frente (3x3 para pedra/terra, 1x2 para minério) ou escada para baixo se na frente "
            + $"só tem terra. alvo: {words}, ou um id/tag (ex.: \"{Example(s, "iron_ore")}\", \"#{Example(s, "logs")}\"). "
            + "\"pedra\" = pedra e pedregulho (não diorito/andesito/granito). quantidade: 1 a 64 (padrão 1). "
            + "formato (opcional): auto, visivel (só o que está à vista), tunel, escada. largura/altura (opcional): do "
            + "túnel/escada (ex.: 3 e 3). direcao (opcional): norte, sul, leste, oeste. Faz a ferramenta se faltar. "
            + "ok = começou; o fim chega como evento.",
            async (a, ct) =>
            {
                if (Blank(a.Target) is null)
                {
                    return "erro: informe alvo (ex.: \"pedra\", \"ferro\", \"madeira\")";
                }

                if (game.Vocabulary.Resolve(a.Target) is not { } spec)
                {
                    return $"erro: não sei o que é \"{a.Target}\"; use {words} ou um id";
                }

                if (!TryPattern(a.Shape, out var pattern))
                {
                    return "erro: formato deve ser auto, visivel, tunel ou escada";
                }

                if (!TryFacing(a.Direction, out var facing))
                {
                    return "erro: direcao deve ser norte, sul, leste ou oeste";
                }

                var count = Math.Clamp(a.Count ?? 1, 1, MaxMineCount);
                var options = new GatherOptions
                {
                    Pattern = pattern,
                    Direction = facing,
                    Width = Math.Clamp(a.Width ?? 0, 0, 5),
                    Height = Math.Clamp(a.Height ?? 0, 0, 5),
                    Radius = a.Radius is { } r && double.IsFinite(r) && r > 0 ? (int)Math.Clamp(r, 4, 48) : 24,
                };
                _ = VoxelJobs.Start(s, id, "gather", (w, c) => w.GatherAsync(spec, count, options, c));
                return string.Create(CultureInfo.InvariantCulture, $"ok: juntando {count} de {spec.Label}; o fim chega como evento");
            });
        Define<ObtainArgs>(
            "obter",
            CapabilityNames.CompanionDig,
            "AÇÃO COMPLETA para pedidos de material como \"procura ferro\", \"pega madeira\", \"me traz 20 pedras\": fica com "
            + "PELO MENOS a quantidade (o que já carrega conta), fazendo a ferramenta se faltar (mesa, gravetos, picareta), "
            + "procurando em volta, indo a caverna/ravina/paredão com o alvo à vista, senão cavando escada até a camada "
            + $"certa; depois volta ao dono. alvo: {words}, ou um id/tag. quantidade: 1 a 64 (padrão 1). Para esses pedidos "
            + "prefira obter. ok = começou; o andamento e o fim chegam como eventos.",
            async (a, ct) =>
            {
                if (Blank(a.Target) is null)
                {
                    return "erro: informe alvo (ex.: \"ferro\", \"carvão\", \"madeira\")";
                }

                if (VoxelWorker.ShapeOf(a.Target) is not null)
                {
                    return "erro: obter é para materiais; para achar um lugar (caverna, ravina, paredão) use procurar";
                }

                if (game.Vocabulary.Resolve(a.Target) is not { } spec)
                {
                    return $"erro: não sei o que é \"{a.Target}\"; use {words} ou um id";
                }

                var count = Math.Clamp(a.Count ?? 1, 1, MaxMineCount);
                var owner = await VoxelJobs.OwnerOfAsync(s, id, ct).ConfigureAwait(false);
                _ = VoxelJobs.Start(s, id, "obtain", (w, c) => w.ObtainAsync(spec.Key, count, owner, null, c));
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"ok: indo obter {count} de {spec.Label} (ferramenta, busca, mineração e volta); o andamento e o fim chegam como eventos");
            });
        Define<ExploreArgs>(
            "procurar",
            CapabilityNames.WorldBlocks,
            "Só ACHA e vai até perto: um material (o bloco à vista mais perto, senão o lugar com mais dele à vista) ou uma "
            + "forma de terreno (caverna, ravina, paredão/montanha), sem minerar. alvo: material, id ou forma. distancia: "
            + "raio em blocos (opcional; padrão 48, máximo 64). ok = começou; o fim chega como evento.",
            async (a, ct) =>
            {
                var target = Blank(a.Target);
                if (target is null)
                {
                    return "erro: informe alvo (ex.: \"ferro\", \"caverna\")";
                }

                if (VoxelWorker.ShapeOf(target) is null && game.Vocabulary.Resolve(target) is null)
                {
                    return $"erro: não sei o que é \"{target}\"; use {words}, caverna, ravina, paredão ou um id";
                }

                var radius = a.Distance is { } d && double.IsFinite(d) && d > 0 ? (int)Math.Min(d, MaxExploreDistance) : 48;
                _ = VoxelJobs.Start(s, id, "explore", (w, c) => w.ExploreAsync(target, radius, c));
                return string.Create(CultureInfo.InvariantCulture, $"ok: procurando {target} a até {radius} blocos; o fim chega como evento");
            });
        Define<StaircaseArgs>(
            "cavar_escada",
            CapabilityNames.CompanionDig,
            "Cava uma escada para baixo (degraus, dá para voltar). profundidade: degraus (1 a 64). largura (opcional, 1 a 3). "
            + "direcao (opcional): norte, sul, leste, oeste (padrão: para onde está virado). Para buscar minério prefira obter. "
            + "ok = começou; o fim chega como evento.",
            async (a, ct) =>
            {
                if (a.Depth is not { } requested || requested < 1)
                {
                    return $"erro: informe profundidade (1 a {MaxStaircaseDepth} blocos)";
                }

                if (!TryFacing(a.Direction, out var facing))
                {
                    return "erro: direcao deve ser norte, sul, leste ou oeste";
                }

                var depth = Math.Min(requested, MaxStaircaseDepth);
                var width = Math.Clamp(a.Width ?? 1, 1, 3);
                _ = VoxelJobs.Start(s, id, "staircase", (w, c) => w.StaircaseAsync(facing, depth, width, null, c));
                return string.Create(CultureInfo.InvariantCulture, $"ok: cavando uma escada de {depth} degraus; o fim chega como evento");
            });
        Define<TunnelArgs>(
            "cavar_tunel",
            CapabilityNames.CompanionDig,
            "Cava um túnel reto. comprimento: blocos (1 a 64). largura e altura (opcional; padrão 1x2, ex.: 3x3). direcao "
            + "(opcional): norte, sul, leste, oeste (padrão: para onde está virado). Para na água/lava. ok = começou; o fim "
            + "chega como evento.",
            async (a, ct) =>
            {
                if (a.Length is not { } length || length < 1)
                {
                    return $"erro: informe comprimento (1 a {MaxTunnelLength} blocos)";
                }

                if (!TryFacing(a.Direction, out var facing))
                {
                    return "erro: direcao deve ser norte, sul, leste ou oeste";
                }

                var len = Math.Min(length, MaxTunnelLength);
                var width = Math.Clamp(a.Width ?? 1, 1, 5);
                var height = Math.Clamp(a.Height ?? 2, 2, 5);
                _ = VoxelJobs.Start(s, id, "tunnel", (w, c) => w.TunnelAsync(facing, len, width, height, null, c));
                return string.Create(CultureInfo.InvariantCulture, $"ok: cavando um túnel {width}x{height} de {len} blocos; o fim chega como evento");
            });
        Define<BlockArgs>(
            "quebrar_bloco",
            CapabilityNames.CompanionDig,
            "Quebra UM bloco exato (x, y, z): vai até alcançar (cavando/construindo se preciso) e quebra, recolhendo o que "
            + "cair. Use para decidir bloco a bloco. ok = começou; o fim chega como evento.",
            (a, ct) =>
            {
                if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(a.Z))
                {
                    return Task.FromResult("erro: informe x, y e z");
                }

                var cell = Cell.Of(new Vec3(a.X, a.Y, a.Z));
                _ = VoxelJobs.Start(s, id, "break", async (w, c) =>
                {
                    var r = await w.BreakAtAsync(cell, approach: true, c).ConfigureAwait(false);
                    return r.Success
                        ? WorkResult.Ok($"quebrei o bloco em {cell.X} {cell.Y} {cell.Z}" + (r.Text("drop") is { Length: > 0 } d ? $" ({d})" : ""), 1)
                        : WorkResult.Fail($"não consegui quebrar o bloco em {cell.X} {cell.Y} {cell.Z} ({r.Reason}{(r.Text("needed") is { Length: > 0 } n ? ": precisa de " + n : "")})", r.Reason ?? "failed");
                });
                return Task.FromResult(string.Create(CultureInfo.InvariantCulture, $"ok: indo quebrar o bloco em ({cell.X}, {cell.Y}, {cell.Z})"));
            });
        Define<ComeArgs>(
            "vir_ate",
            CapabilityNames.WorldBlocks,
            "VEM ATÉ alguém (\"vem aqui\", \"vem até mim\"): vai pelo caminho do host, cavando e fazendo ponte se precisar, "
            + "até ficar perto. alvo: id da entidade (opcional; vazio = o dono). Para ir junto o tempo todo use seguir. "
            + "ok = começou; o fim chega como evento.",
            async (a, ct) =>
            {
                var target = Blank(a.TargetId) ?? await VoxelJobs.OwnerOfAsync(s, id, ct).ConfigureAwait(false);
                if (target is null)
                {
                    return "erro: não sei quem é o dono; informe alvo";
                }

                _ = VoxelJobs.Start(s, id, "come", (w, c) => w.ComeToAsync(target, 2.5, c));
                return $"ok: indo até {target}";
            });
    }

    private static bool TryPattern(string? text, out DigPattern pattern)
    {
        pattern = DigPattern.Auto;
        var key = Blank(text) is { } t ? VoxelVocabulary.Normalize(t) : null;
        switch (key)
        {
            case null or "auto" or "automatico":
                return true;
            case "visivel" or "visiveis" or "a vista" or "visible":
                pattern = DigPattern.Visible;
                return true;
            case "tunel" or "tunnel" or "reto" or "para frente":
                pattern = DigPattern.Tunnel;
                return true;
            case "escada" or "degrau" or "degraus" or "staircase" or "stairs":
                pattern = DigPattern.Staircase;
                return true;
            default:
                return false;
        }
    }

    private static bool TryFacing(string? text, out Facing? facing)
    {
        facing = null;
        if (Blank(text) is not { } t)
        {
            return true;
        }

        if (Facing.Parse(t) is { } f)
        {
            facing = f;
            return true;
        }

        return false;
    }

    /// <summary>Argumentos de <c>minerar</c>.</summary>
    /// <param name="Target">O que juntar (JSON <c>alvo</c>): palavra do vocabulário, id ou tag.</param>
    /// <param name="Count">Quantos (JSON <c>quantidade</c>; 1..64).</param>
    /// <param name="Radius">Raio do que está à vista (JSON <c>raio</c>).</param>
    /// <param name="Shape">auto, visivel, tunel ou escada (JSON <c>formato</c>).</param>
    /// <param name="Width">Largura do túnel/escada (JSON <c>largura</c>).</param>
    /// <param name="Height">Altura do túnel (JSON <c>altura</c>).</param>
    /// <param name="Direction">norte, sul, leste ou oeste (JSON <c>direcao</c>).</param>
    public sealed record MineArgs(
        [property: JsonPropertyName("alvo")] string Target,
        [property: JsonPropertyName("quantidade")] int? Count = null,
        [property: JsonPropertyName("raio")] double? Radius = null,
        [property: JsonPropertyName("formato")] string? Shape = null,
        [property: JsonPropertyName("largura")] int? Width = null,
        [property: JsonPropertyName("altura")] int? Height = null,
        [property: JsonPropertyName("direcao")] string? Direction = null);

    /// <summary>Argumentos de <c>obter</c>.</summary>
    /// <param name="Target">O que obter (JSON <c>alvo</c>).</param>
    /// <param name="Count">Quantos (JSON <c>quantidade</c>; 1..64).</param>
    public sealed record ObtainArgs(
        [property: JsonPropertyName("alvo")] string Target,
        [property: JsonPropertyName("quantidade")] int? Count = null);

    /// <summary>Argumentos de <c>procurar</c>.</summary>
    /// <param name="Target">Material, id ou forma (JSON <c>alvo</c>).</param>
    /// <param name="Distance">Raio em blocos (JSON <c>distancia</c>).</param>
    public sealed record ExploreArgs(
        [property: JsonPropertyName("alvo")] string Target,
        [property: JsonPropertyName("distancia")] double? Distance = null);

    /// <summary>Argumentos de <c>cavar_escada</c>.</summary>
    /// <param name="Depth">Degraus (JSON <c>profundidade</c>).</param>
    /// <param name="Width">Largura (JSON <c>largura</c>).</param>
    /// <param name="Direction">Direção (JSON <c>direcao</c>).</param>
    public sealed record StaircaseArgs(
        [property: JsonPropertyName("profundidade")] int? Depth,
        [property: JsonPropertyName("largura")] int? Width = null,
        [property: JsonPropertyName("direcao")] string? Direction = null);

    /// <summary>Argumentos de <c>cavar_tunel</c>.</summary>
    /// <param name="Length">Comprimento (JSON <c>comprimento</c>).</param>
    /// <param name="Width">Largura (JSON <c>largura</c>).</param>
    /// <param name="Height">Altura (JSON <c>altura</c>).</param>
    /// <param name="Direction">Direção (JSON <c>direcao</c>).</param>
    public sealed record TunnelArgs(
        [property: JsonPropertyName("comprimento")] int? Length,
        [property: JsonPropertyName("largura")] int? Width = null,
        [property: JsonPropertyName("altura")] int? Height = null,
        [property: JsonPropertyName("direcao")] string? Direction = null);

    /// <summary>Argumentos de <c>quebrar_bloco</c>.</summary>
    /// <param name="X">X do bloco.</param>
    /// <param name="Y">Y do bloco.</param>
    /// <param name="Z">Z do bloco.</param>
    public sealed record BlockArgs(double X, double Y, double Z);

    /// <summary>Argumentos de <c>vir_ate</c>.</summary>
    /// <param name="TargetId">Id da entidade (JSON <c>alvo</c>; vazio = o dono).</param>
    public sealed record ComeArgs([property: JsonPropertyName("alvo")] string? TargetId = null);
}
