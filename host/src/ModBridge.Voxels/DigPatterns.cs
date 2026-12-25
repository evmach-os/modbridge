namespace ModBridge.Voxels;

/// <summary>
/// Uma etapa de escavação: quebrar <see cref="Break"/> (na ordem: de cima para baixo, o centro antes dos lados) e então
/// ficar de pé em <see cref="Stand"/>.
/// </summary>
/// <param name="Stand">Onde ficam os pés depois da etapa.</param>
/// <param name="Break">O que quebrar.</param>
public sealed record DigStage(Cell Stand, IReadOnlyList<Cell> Break);

/// <summary>Como cavar ao procurar um recurso que não está à vista.</summary>
public enum DigPattern
{
    /// <summary>Decide pelo terreno: túnel reto se o recurso está na frente; escada para baixo se na frente é terra/superfície.</summary>
    Auto,

    /// <summary>Só o que está à vista (não cava procurando).</summary>
    Visible,

    /// <summary>Túnel reto para a frente.</summary>
    Tunnel,

    /// <summary>Escada para baixo.</summary>
    Staircase,
}

/// <summary>
/// Os padrões de escavação, só geometria (o <see cref="VoxelWorker"/> executa): túnel de qualquer largura e altura
/// (1x2, 2x2, 3x3...) e escada para baixo. Novos padrões são só mais listas de etapas — sem nada no jogo.
/// </summary>
public static class DigPatterns
{
    /// <summary>
    /// Túnel reto: <paramref name="length"/> etapas na direção <paramref name="dir"/>, com <paramref name="width"/>
    /// de largura (1 = só a frente; 2 = frente + direita; 3 = esquerda, frente e direita) e <paramref name="height"/> de
    /// altura a partir dos pés.
    /// </summary>
    public static IReadOnlyList<DigStage> Tunnel(Cell feet, Facing dir, int length, int width = 1, int height = 2)
    {
        var stages = new List<DigStage>(Math.Max(0, length));
        var lateral = Lateral(dir, width);
        for (var i = 1; i <= length; i++)
        {
            var center = feet.Step(dir, i);
            var cells = new List<Cell>(lateral.Count * Math.Max(2, height));
            for (var h = Math.Max(2, height) - 1; h >= 0; h--)
            {
                foreach (var side in lateral)
                {
                    cells.Add(center.Step(side.Dir, side.N).Offset(0, h, 0));
                }
            }

            stages.Add(new DigStage(center, cells));
        }

        return stages;
    }

    /// <summary>
    /// Escada para baixo: cada etapa desce 1 bloco e avança 1 na direção <paramref name="dir"/>, com 3 de altura
    /// livre (a cabeça passa ao descer) e <paramref name="width"/> de largura, até <paramref name="depth"/> blocos.
    /// </summary>
    public static IReadOnlyList<DigStage> StaircaseDown(Cell feet, Facing dir, int depth, int width = 1)
    {
        var stages = new List<DigStage>(Math.Max(0, depth));
        var lateral = Lateral(dir, width);
        for (var i = 1; i <= depth; i++)
        {
            var stand = feet.Step(dir, i).Offset(0, -i, 0);
            var cells = new List<Cell>(lateral.Count * 3);
            for (var h = 2; h >= 0; h--)
            {
                foreach (var side in lateral)
                {
                    cells.Add(stand.Step(side.Dir, side.N).Offset(0, h, 0));
                }
            }

            stages.Add(new DigStage(stand, cells));
        }

        return stages;
    }

    /// <summary>
    /// Escada para cima: cada etapa sobe 1 e avança 1 (abre a célula da frente na altura nova e o teto acima da cabeça
    /// de onde está).
    /// </summary>
    public static IReadOnlyList<DigStage> StaircaseUp(Cell feet, Facing dir, int height, int width = 1)
    {
        var stages = new List<DigStage>(Math.Max(0, height));
        var lateral = Lateral(dir, width);
        var from = feet;
        for (var i = 1; i <= height; i++)
        {
            var stand = feet.Step(dir, i).Offset(0, i, 0);
            var cells = new List<Cell> { from.Offset(0, 2, 0) };
            for (var h = 1; h >= 0; h--)
            {
                foreach (var side in lateral)
                {
                    cells.Add(stand.Step(side.Dir, side.N).Offset(0, h, 0));
                }
            }

            stages.Add(new DigStage(stand, cells));
            from = stand;
        }

        return stages;
    }

    // O centro primeiro, depois esquerda e direita (largura 2 = centro + direita).
    private static List<(Facing Dir, int N)> Lateral(Facing dir, int width)
    {
        var w = Math.Clamp(width, 1, 5);
        var list = new List<(Facing, int)> { (dir, 0) };
        for (var k = 1; list.Count < w; k++)
        {
            list.Add((dir.Right, k));
            if (list.Count < w)
            {
                list.Add((dir.Left, k));
            }
        }

        return list;
    }
}
