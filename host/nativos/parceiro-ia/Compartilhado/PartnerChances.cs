// PartnerChances — o que dá para melhorar AGORA com o que ele carrega (modo autônomo, Minecraft).
//
// As necessidades do PartnerAutonomy são uma lista geral. Aqui ele olha a mochila: ganhou 3 barras de ferro e 2 gravetos?
// Então faz a picareta de ferro já, sem passar pela de pedra. Quem faz a conta é o planejador do host (GoalPlanner): está
// "pronto" o que não precisa buscar o material principal — no máximo um pouco de madeira ou pedra para a mesa, os
// gravetos ou a fornalha.
//
// Com pouco ferro, a picareta vem antes: armadura, escudo, machado e balde só depois dela.

/// <summary>Algo que ele já pode fabricar.</summary>
/// <param name="Item">A chave do planejador ("iron_pickaxe").</param>
/// <param name="Score">Os pontos no modo autônomo (abaixo de promessa, acima das necessidades).</param>
public sealed record PartnerChance(string Item, double Score);

public static class PartnerChances
{
    private const int LittleWood = 6;
    private const int LittleStone = 11; // fornalha (8) e picareta de pedra (3)

    /// <summary>O que dá para fabricar agora, do mais importante ao menos.</summary>
    public static IReadOnlyList<PartnerChance> Find(VoxelGame game, InventoryState bag)
    {
        var found = new List<PartnerChance>();
        if (game.Goals is not { } goals)
        {
            return found;
        }

        var pickaxe = game.BestTier(bag, "pickaxe");
        Tool("pickaxe", 7.8);
        var iron = goals.Count(bag, "iron_ingot") + goals.Count(bag, "raw_iron");
        if (pickaxe >= 3 || iron >= 5 || game.BestTier(bag, "sword") == 0)
        {
            Tool("sword", 7.4);
        }

        if (pickaxe >= 3)
        {
            Wear("chestplate", 6.6);
            Wear("leggings", 6.5);
            Wear("helmet", 6.4);
            Wear("boots", 6.3);
            Once("shield", 6.2);
            Tool("axe", 6.0);
            Once("bucket", 4.8);
        }

        return found.OrderByDescending(c => c.Score).ToList();

        void Tool(string tool, double score) => Best(tool, game.BestTier(bag, tool), score);

        void Wear(string piece, double score) =>
            Best(piece, Math.Max(game.BestTier(bag, piece), bag.Armor.Select(i => game.ToolTier(i.Id, piece)).DefaultIfEmpty(0).Max()), score);

        // O melhor material que já dá: diamante, senão ferro.
        void Best(string kind, int have, double score)
        {
            for (var tier = 4; tier >= 3 && tier > have; tier--)
            {
                if (Ready(goals, bag, GoalPlanner.ToolItem(kind, tier)))
                {
                    found.Add(new(GoalPlanner.ToolItem(kind, tier), score));
                    return;
                }
            }
        }

        void Once(string item, double score)
        {
            if (!VoxelGame.Carried(bag).Any(i => i.Id.EndsWith(item, StringComparison.Ordinal)) && Ready(goals, bag, item))
            {
                found.Add(new(item, score));
            }
        }
    }

    /// <summary>O que ele carrega que serve para fabricar algo: quando muda, vale pensar de novo.</summary>
    public static IReadOnlySet<string> Materials(VoxelGame game, InventoryState bag) =>
        game.Goals is not { } goals ? new HashSet<string>()
        : VoxelGame.Carried(bag).Select(i => goals.KeyOf(i.Id)).Where(k => goals.Recipes.Values.Any(r => r.Needs.Any(n => n.Item == k))).ToHashSet(StringComparer.Ordinal);

    private static bool Ready(GoalPlanner goals, InventoryState bag, string item)
    {
        var plan = goals.Plan(bag, item, 1);
        return plan.Ok && plan.Steps.Where(s => s.Kind == GoalStepKind.Gather).All(s => s.Item switch
        {
            "log" => s.Count <= LittleWood,
            "cobblestone" => s.Count <= LittleStone,
            _ => false,
        });
    }
}
