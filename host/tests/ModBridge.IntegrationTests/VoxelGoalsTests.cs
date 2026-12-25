using Xunit;
using ModBridge.Protocol.V1;
using ModBridge.Voxels;

namespace ModBridge.IntegrationTests;

/// <summary>O planejador de trás para frente (GoalPlanner): só a conta, sem jogo.</summary>
public sealed class VoxelGoalsTests
{
    private static readonly GoalPlanner Goals = VoxelGame.For("minecraft").Goals!;

    [Fact]
    public void Iron_FromNothing_GoesBackToWood()
    {
        var plan = Goals.Plan(Bag(), "ferro", 3);

        Assert.True(plan.Ok, plan.Problem);
        Assert.Equal(["log", "wooden_pickaxe", "cobblestone", "stone_pickaxe", "raw_iron"], plan.Visible.Select(s => s.Item));
        Assert.Equal(3, plan.Steps[^1].Count);
        Simulate(plan, Bag());
    }

    [Fact]
    public void Diamond_NeedsTheWholeChain_WithTheFurnace()
    {
        var plan = Goals.Plan(Bag(), "minecraft:diamond", 1);

        Assert.True(plan.Ok, plan.Problem);
        Assert.Equal(
            ["log", "wooden_pickaxe", "cobblestone", "furnace", "stone_pickaxe", "raw_iron", "iron_ingot", "iron_pickaxe", "diamond"],
            plan.Visible.Select(s => s.Item));
        Assert.Equal(GoalStepKind.Smelt, plan.Steps.Single(s => s.Item == "iron_ingot").Kind);
        Simulate(plan, Bag());
    }

    [Fact]
    public void WhatHeCarries_IsNotGatheredAgain()
    {
        Assert.Equal(["raw_iron"], Goals.Plan(Bag(("minecraft:iron_pickaxe", 1)), "ferro", 3).Steps.Select(s => s.Item));
        Assert.Empty(Goals.Plan(Bag(("minecraft:raw_iron", 5)), "ferro", 3).Steps);

        var pick = Goals.Plan(Bag(("minecraft:cobblestone", 3), ("minecraft:stick", 2), ("minecraft:crafting_table", 1)), "minecraft:stone_pickaxe", 1);
        Assert.Equal(["stone_pickaxe"], pick.Steps.Select(s => s.Item));
    }

    [Theory]
    [InlineData("torch", 8)]
    [InlineData("bucket", 1)]
    [InlineData("iron_chestplate", 1)]
    [InlineData("shield", 1)]
    [InlineData("diamond_pickaxe", 1)]
    [InlineData("golden_sword", 1)]
    [InlineData("oak_door", 1)]
    [InlineData("glass", 10)]
    [InlineData("chest", 2)]
    public void EveryPlan_CanBeCarriedOut_InOrder(string item, int count)
    {
        foreach (var bag in new[] { Bag(), Bag(("minecraft:birch_log", 2), ("minecraft:cobblestone", 5), ("minecraft:coal", 1)) })
        {
            var plan = Goals.Plan(bag, item, count);
            Assert.True(plan.Ok, plan.Problem);
            var end = Simulate(plan, bag);
            Assert.True(end.GetValueOrDefault(Goals.KeyOf(item)) >= count, $"{item}: {end.GetValueOrDefault(Goals.KeyOf(item))}");
        }
    }

    [Fact]
    public void Planks_ComeFromTheLog_NotFromTheSaplingHePickedUp()
    {
        var bag = Bag(("minecraft:birch_sapling", 5), ("minecraft:oak_log", 2));
        Assert.Equal("minecraft:oak_planks", Goals.CraftId("planks", bag));
    }

    [Fact]
    public void Planks_OfMixedLogs_AreMadeOneTreeAtATime()
    {
        var bag = Bag(("minecraft:oak_log", 1), ("minecraft:birch_log", 1));
        var id = Goals.CraftId("planks", bag);
        Assert.Equal(4, Goals.CraftCount(id, 8, bag)); // 8 de uma árvore só não dá: o jogo recusava
        Assert.Equal(8, Goals.CraftCount("minecraft:oak_planks", 8, Bag(("minecraft:oak_log", 5))));
        Assert.Equal(1, Goals.CraftCount("minecraft:chest", 1, bag));
    }

    [Fact]
    public void Unknown_SaysSo_AndWoodFollowsWhatHeCarries()
    {
        Assert.False(Goals.Plan(Bag(), "minecraft:elytra", 1).Ok);
        Assert.Equal("minecraft:birch_planks", Goals.CraftId("planks", Bag(("minecraft:birch_log", 1))));
        Assert.Equal("minecraft:oak_planks", Goals.CraftId("planks", Bag(("minecraft:jungle_planks", 4), ("minecraft:oak_log", 1)))); // visto no jogo
        Assert.Equal("minecraft:jungle_door", Goals.CraftId("oak_door", Bag(("minecraft:birch_log", 9), ("minecraft:jungle_planks", 6))));
        Assert.Equal("minecraft:dark_oak_door", Goals.CraftId("oak_door", Bag(("minecraft:dark_oak_planks", 6))));
        Assert.Equal("minecraft:stone_pickaxe", Goals.CraftId("stone_pickaxe", Bag(("minecraft:birch_log", 1))));
    }

    // Faz o plano num inventário de mentira, cobrando ferramenta, mesa, fornalha, combustível e ingredientes a cada passo.
    private static Dictionary<string, int> Simulate(GoalPlan plan, InventoryState bag)
    {
        var game = VoxelGame.For("minecraft");
        var have = VoxelGame.Carried(bag).GroupBy(i => Goals.KeyOf(i.Id)).ToDictionary(g => g.Key, g => g.Sum(i => i.Count));
        void Take(string key, int n)
        {
            Assert.True(have.GetValueOrDefault(key) >= n, $"falta {key}: tem {have.GetValueOrDefault(key)}, precisa {n}");
            have[key] = have.GetValueOrDefault(key) - n;
        }

        foreach (var step in plan.Steps)
        {
            if (step.Kind == GoalStepKind.Gather)
            {
                var source = Goals.Sources[step.Item];
                Assert.True(source.Tool.Length == 0 || have.Any(h => h.Value > 0 && game.ToolTier("minecraft:" + h.Key, source.Tool) >= source.Tier), $"sem ferramenta para {step.Item}");
            }
            else if (Goals.Recipes.TryGetValue(step.Item, out var recipe))
            {
                Assert.True(!recipe.Table || have.GetValueOrDefault("crafting_table") > 0, $"sem mesa para {step.Item}");
                Assert.True(!recipe.Furnace || have.GetValueOrDefault("furnace") > 0, $"sem fornalha para {step.Item}");
                foreach (var (item, per) in recipe.Needs)
                {
                    Take(item, per * step.Count / recipe.Output);
                }

                if (recipe.Furnace)
                {
                    var coal = Math.Min(have.GetValueOrDefault("coal"), (step.Count + 7) / 8);
                    Take("coal", coal * 8 >= step.Count ? coal : 0);
                    Take("log", coal * 8 >= step.Count ? 0 : (int)Math.Ceiling(step.Count / 1.5));
                }
            }

            have[step.Item] = have.GetValueOrDefault(step.Item) + step.Count;
        }

        return have;
    }

    private static InventoryState Bag(params (string Id, int Count)[] items)
    {
        var bag = new InventoryState();
        bag.Backpack.AddRange(items.Select(i => new InventoryItem { Id = i.Id, Count = i.Count }));
        return bag;
    }
}
