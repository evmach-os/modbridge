using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using ModBridge.Voxels;
using Xunit;

namespace ModBridge.Ai.Tests.Voxels;

/// <summary>
/// Protocolo 1.8 sem bridge: o motor de blocos do host (<c>ModBridge.Voxels</c>) sobre um mundo falso — região de
/// blocos, mapa, pathfinder, padrões de escavação, direções e o vocabulário ("pedra" não é diorito).
/// </summary>
public sealed class VoxelsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void BlockRegion_From_ReadsPaletteCellsAndInfo()
    {
        var world = new FakeWorld();
        world[new Cell(1, 64, 0)] = "test:stone";
        var r = BlockRegion.From(world.Read(new Cell(0, 63, 0), new Cell(2, 64, 1)));

        Assert.Equal("test:air", r.AirId);
        Assert.Equal((0, 63, 0, 3, 2, 2), (r.MinX, r.MinY, r.MinZ, r.SizeX, r.SizeY, r.SizeZ));
        Assert.Equal("test:stone", r.IdAt(1, 64, 0));
        Assert.Equal("test:air", r.IdAt(0, 64, 0));
        Assert.Equal("test:dirt", r.IdAt(0, 63, 1));
        Assert.Equal("", r.IdAt(9, 9, 9)); // fora = desconhecido
        Assert.True(r.InfoOf("test:stone")!.Solid);
        Assert.Equal(12, r.Cells().Count());
    }

    [Fact]
    public async Task Map_LoadsSections_AndRemembersChanges()
    {
        var world = new FakeWorld();
        var map = world.Map();
        await map.EnsureAroundAsync(new Cell(0, 64, 0), 4, 4, Ct);

        Assert.True(map.IsLoaded(new Cell(0, 64, 0)));
        Assert.True(map[new Cell(0, 63, 0)].Floor);
        Assert.True(map[new Cell(0, 64, 0)].IsAir);
        Assert.True(map[new Cell(0, 50, 0)].Breakable);
        Assert.Equal(2, map[new Cell(0, 50, 0)].Tier);
        Assert.Equal("pickaxe", map[new Cell(0, 50, 0)].Tool);

        map.SetAir(new Cell(0, 63, 0));
        Assert.True(map[new Cell(0, 63, 0)].IsAir);
        Assert.False(map[new Cell(500, 64, 500)].Known); // não carregado = desconhecido (parede)
    }

    [Fact]
    public async Task Pathfinder_WalksOnFlatGround_WithoutDigging()
    {
        var world = new FakeWorld();
        var map = world.Map();
        await map.EnsureAsync(new Cell(-4, 56, -4), new Cell(12, 72, 4), Ct);

        var path = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(8, 64, 0), 0, new PathOptions());

        Assert.True(path.Reachable, path.Reason);
        Assert.Equal(0, path.DigCount);
        Assert.Equal(0, path.BuildCount);
        Assert.Equal(new Cell(8, 64, 0), path.Steps[^1].Stand);
        Assert.Equal(8, path.Steps.Count);
    }

    [Fact]
    public async Task Pathfinder_ClimbsOneBlock_AndGoesAroundAWall()
    {
        var world = new FakeWorld();
        world[new Cell(2, 64, 0)] = "test:stone"; // degrau
        for (var z = -2; z <= 2; z++)
        {
            for (var y = 64; y <= 67; y++)
            {
                world[new Cell(5, y, z)] = "test:stone"; // parede com passagem em z = 3
            }
        }

        var map = world.Map();
        await map.EnsureAsync(new Cell(-4, 56, -6), new Cell(12, 72, 6), Ct);
        var path = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(8, 64, 0), 0, new PathOptions());

        Assert.True(path.Reachable, path.Reason);
        Assert.Equal(0, path.DigCount);
        Assert.Contains(path.Steps, s => s.Stand == new Cell(2, 65, 0) || s.Stand.Z != 0); // subiu o degrau ou desviou
        Assert.Contains(path.Steps, s => s.Stand.X == 5 && Math.Abs(s.Stand.Z) >= 3); // contornou a parede
    }

    [Fact]
    public async Task Pathfinder_DigsOnlyWhenAllowed()
    {
        var world = new FakeWorld();
        var map = world.Map();
        await map.EnsureAsync(new Cell(-4, 50, -4), new Cell(12, 72, 4), Ct);
        var inside = new Cell(6, 58, 0); // dentro da pedra

        var noDig = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), inside, 0, new PathOptions());
        var dig = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), inside, 0, new PathOptions { AllowDig = true });

        Assert.False(noDig.Reachable);
        Assert.True(dig.Reachable, dig.Reason);
        Assert.True(dig.DigCount > 0);
        Assert.Equal((inside.X, inside.Z), (dig.Steps[^1].Stand.X, dig.Steps[^1].Stand.Z));
        Assert.InRange(dig.Steps[^1].Stand.Y, inside.Y - 1, inside.Y + 1); // FindTo aceita ±1 na altura
    }

    [Fact]
    public async Task Pathfinder_TowersOutOfAHole_OnlyWithBlocks()
    {
        var world = new FakeWorld();
        for (var y = 59; y <= 63; y++)
        {
            for (var x = -1; x <= 1; x++)
            {
                for (var z = -1; z <= 1; z++)
                {
                    world[new Cell(x, y, z)] = "test:air"; // poço 3x3 com 5 de fundo
                }
            }
        }

        var map = world.Map();
        await map.EnsureAsync(new Cell(-8, 50, -8), new Cell(8, 72, 8), Ct);
        var bottom = new Cell(0, 59, 0);
        var outside = new Cell(4, 64, 0);
        var tower = new PathOptions { AllowBuild = true, AllowPillar = true, BuildBlocks = 8 };

        var path = VoxelPathfinder.FindTo(map, bottom, outside, 0, tower);

        Assert.True(path.Reachable);
        Assert.InRange(path.BuildCount, 4, 8);
        Assert.All(path.Steps.Where(s => s.PlaceFace == "up"), s => Assert.Equal(s.Stand.Down, s.Place));
        Assert.False(VoxelPathfinder.FindTo(map, bottom, outside, 0, tower with { BuildBlocks = 2 }).Reachable);
        Assert.False(VoxelPathfinder.FindTo(map, bottom, outside, 0, tower with { AllowPillar = false }).Reachable);
        Assert.True(VoxelPathfinder.FindTo(map, bottom, outside, 0, new PathOptions { AllowDig = true }).Reachable); // cavando degraus
    }

    [Fact]
    public async Task Pathfinder_GoesAroundCostlyBlocks_ButOpensThemWithNoOtherWay()
    {
        var world = new FakeWorld();
        for (var y = 30; y <= 120; y++)
        {
            for (var z = -80; z <= 80; z++)
            {
                world[new Cell(3, y, z)] = "test:dirt"; // uma parede que fecha tudo
            }
        }

        var map = world.Map();
        await map.EnsureAsync(new Cell(-4, 62, -8), new Cell(10, 71, 8), Ct);
        var costly = Enumerable.Range(64, 3).SelectMany(y => Enumerable.Range(-2, 5).Select(z => new Cell(3, y, z))).ToDictionary(c => c, _ => 40.0);
        var o = new PathOptions { AllowDig = true, Costly = costly };

        var around = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(6, 64, 0), 0, o);
        Assert.True(around.Reachable);
        Assert.DoesNotContain(around.Steps.SelectMany(s => s.Break), costly.ContainsKey);

        var all = Enumerable.Range(30, 91).SelectMany(y => Enumerable.Range(-80, 161).Select(z => new Cell(3, y, z))).ToDictionary(c => c, _ => 40.0);
        var through = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(6, 64, 0), 0, o with { Costly = all });
        Assert.True(through.Reachable);
        Assert.Equal(2, through.DigCount);
    }

    [Fact]
    public async Task Pathfinder_BridgesAGap_OnlyWithBlocks()
    {
        var world = new FakeWorld();
        for (var x = 3; x <= 4; x++)
        {
            for (var z = -80; z <= 80; z++) // o mapa lê seções inteiras de 16: a fenda passa delas
            {
                for (var y = 40; y <= 63; y++)
                {
                    world[new Cell(x, y, z)] = "test:air"; // fenda funda, de ponta a ponta
                }
            }
        }

        var map = world.Map();
        await map.EnsureAsync(new Cell(-2, 38, -6), new Cell(9, 70, 6), Ct);

        var noBuild = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(7, 64, 0), 0, new PathOptions { MaxNodes = 4000 });
        var build = VoxelPathfinder.FindTo(map, new Cell(0, 64, 0), new Cell(7, 64, 0), 0, new PathOptions { AllowBuild = true, BuildBlocks = 8 });

        Assert.False(noBuild.Reachable);
        Assert.True(build.Reachable, build.Reason);
        Assert.Equal(2, build.BuildCount);
        Assert.All(build.Steps.Where(s => s.Place is not null), s => Assert.Equal(63, s.Place!.Value.Y));
    }

    [Fact]
    public async Task SafeToBreak_RefusesNextToLiquid()
    {
        var world = new FakeWorld();
        world[new Cell(3, 60, 0)] = "test:lava";
        var map = world.Map();
        await map.EnsureAroundAsync(new Cell(0, 60, 0), 6, 4, Ct);

        Assert.False(VoxelPathfinder.SafeToBreak(map, new Cell(2, 60, 0)));
        Assert.True(VoxelPathfinder.SafeToBreak(map, new Cell(-2, 60, 0)));
        Assert.False(VoxelPathfinder.SafeToBreak(map, new Cell(-2, 60, 0), new PathOptions { NoBreak = new HashSet<Cell> { new(-2, 60, 0) } }));
        Assert.False(VoxelPathfinder.SafeToBreak(map, new Cell(0, 64, 0))); // ar não se quebra
    }

    [Fact]
    public void DigPatterns_Tunnel3x3_TopToBottom_CenterFirst()
    {
        var stages = DigPatterns.Tunnel(new Cell(0, 64, 0), Facing.East, 2, width: 3, height: 3);

        Assert.Equal(2, stages.Count);
        Assert.Equal(new Cell(1, 64, 0), stages[0].Stand);
        Assert.Equal(9, stages[0].Break.Count);
        Assert.Equal(new Cell(1, 66, 0), stages[0].Break[0]); // topo, centro
        Assert.Equal(new[] { 66, 66, 66, 65, 65, 65, 64, 64, 64 }, stages[0].Break.Select(c => c.Y).ToArray());
        Assert.Equal(new[] { -1, 0, 1 }, stages[1].Break.Select(c => c.Z).Distinct().Order().ToArray());
        Assert.All(stages[1].Break, c => Assert.Equal(2, c.X));
    }

    [Fact]
    public void DigPatterns_StaircaseDown_GoesDownOnePerStep()
    {
        var stages = DigPatterns.StaircaseDown(new Cell(0, 64, 0), Facing.North, 3);

        Assert.Equal(new[] { new Cell(0, 63, -1), new Cell(0, 62, -2), new Cell(0, 61, -3) }, stages.Select(s => s.Stand).ToArray());
        Assert.All(stages, s => Assert.Equal(3, s.Break.Count)); // 3 de altura: a cabeça passa ao descer
    }

    [Theory]
    [InlineData(0, "south")]
    [InlineData(90, "west")]
    [InlineData(180, "north")]
    [InlineData(-90, "east")]
    public void Facing_FromYaw_UsesTheMinecraftConvention(double yaw, string expected) =>
        Assert.Equal(expected, Facing.FromYaw(yaw).Name);

    [Fact]
    public void Facing_Parse_AcceptsPortuguese()
    {
        Assert.Equal(Facing.North, Facing.Parse("norte"));
        Assert.Equal(Facing.East, Facing.Parse("Leste"));
        Assert.Null(Facing.Parse("cima"));
        Assert.Equal(Facing.West, Facing.South.Right);
        Assert.Equal(Facing.East, Facing.South.Left);
    }

    [Fact]
    public void BlockMatcher_ExactPathGlobTagAndExclusion()
    {
        var stone = BlockProps.From("minecraft:stone", new BlockInfo { Id = "minecraft:stone", Solid = true, Hardness = 1.5, Tags = { "minecraft:base_stone_overworld" } }, "minecraft:air");
        var diorite = BlockProps.From("minecraft:diorite", new BlockInfo { Id = "minecraft:diorite", Solid = true, Hardness = 1.5, Tags = { "minecraft:base_stone_overworld" } }, "minecraft:air");

        Assert.True(new BlockMatcher("minecraft:stone").Matches(stone));
        Assert.False(new BlockMatcher("minecraft:stone").Matches(diorite));
        Assert.True(new BlockMatcher("stone").MatchesId("mock:stone"));
        Assert.False(new BlockMatcher("minecraft:stone").MatchesId("mock:stone"));
        Assert.True(new BlockMatcher("*_ore").MatchesId("minecraft:deepslate_iron_ore"));
        Assert.True(new BlockMatcher("#base_stone_overworld").Matches(diorite));
        Assert.False(new BlockMatcher("#base_stone_overworld|!minecraft:diorite").Matches(diorite));
        Assert.True(new BlockMatcher("#minecraft:base_stone_overworld, !minecraft:diorite").Matches(stone));
        Assert.True(new BlockMatcher("mock:stick").MatchesId("mock:item/stick"));
    }

    [Fact]
    public void Vocabulary_CanBeChangedByTheProject()
    {
        var game = VoxelGame.For("minecraft");
        Assert.False(game.Vocabulary.Resolve("pedra")!.Blocks.MatchesId("minecraft:deepslate"));

        game.Vocabulary.Define("pedra", "pedra", "minecraft:stone|minecraft:cobblestone|minecraft:deepslate", "minecraft:cobblestone");
        Assert.True(game.Vocabulary.Resolve("pedras")!.Blocks.MatchesId("minecraft:deepslate"));
        Assert.True(VoxelGame.For("mock").Vocabulary.Resolve("pedra")!.Blocks.MatchesId("mock:cobblestone"));
        Assert.True(VoxelGame.For("outro-jogo").Vocabulary.Resolve("pedra")!.Blocks.MatchesId("qualquer:stone"));
    }

    [Theory]
    [InlineData("minecraft:wooden_pickaxe", "pickaxe", 1)]
    [InlineData("minecraft:golden_pickaxe", "pickaxe", 1)]
    [InlineData("minecraft:stone_pickaxe", "pickaxe", 2)]
    [InlineData("minecraft:iron_pickaxe", "pickaxe", 3)]
    [InlineData("minecraft:diamond_pickaxe", "pickaxe", 4)]
    [InlineData("minecraft:netherite_pickaxe", "pickaxe", 5)]
    [InlineData("mock:item/stone_pickaxe", "pickaxe", 2)]
    [InlineData("minecraft:stone_axe", "pickaxe", 0)]
    [InlineData("minecraft:stone_axe", "axe", 2)]
    [InlineData("minecraft:stone", "pickaxe", 0)]
    public void ToolTier_ByItemName(string item, string tool, int expected) =>
        Assert.Equal(expected, VoxelGame.For("minecraft").ToolTier(item, tool));

    [Fact]
    public void BodyResult_ParsesSeveralDrops()
    {
        var r = new BodyResult(true, null, new Dictionary<string, Value>
        {
            ["drop"] = Value.From("minecraft:gravel x1, minecraft:flint x2"),
            ["collected"] = Value.From(true),
        });

        Assert.Equal(new[] { ("minecraft:gravel", 1), ("minecraft:flint", 2) }, r.Drops.ToArray());
        Assert.Equal(true, r.Flag("collected"));
    }

    /// <summary>
    /// Mundo falso: chão de terra em y = 63, pedra abaixo de 63, ar acima; blocos trocados por célula. Responde como o
    /// <c>GetBlocks</c> do jogo (paleta com o ar no 0 e o <c>BlockInfo</c> de cada id).
    /// </summary>
    [Fact]
    public async Task Worker_LeavesAHole_WithATower_TakingBlocksFromTheWallFirst()
    {
        var world = new FakeWorld();
        for (var y = 58; y <= 63; y++)
        {
            world[new Cell(0, y, 0)] = world[new Cell(1, y, 0)] = "test:air"; // 6 de fundo
        }

        var body = new FakeBody(world, new Cell(0, 58, 0)) { NoSteps = true };
        await using var worker = new VoxelWorker(body, VoxelGame.For("test"), world.Map());

        var r = await worker.GoToAsync(new Vec3(5.5, 64, 0.5), 1, Ct);

        Assert.True(r.Success, r.Message + string.Join("; ", body.Log.Take(60)));
        Assert.InRange(body.Feet.Y, 63, 65);
    }

    [Theory]
    [InlineData("near_building", 0)]
    [InlineData("player_placed", 1)]
    public async Task Worker_OpensABuilding_OnlyWhenThereIsNoWayAround(string protection, int thoughts)
    {
        var world = new FakeWorld();
        for (var y = 30; y <= 120; y++)
        {
            for (var z = -80; z <= 80; z++)
            {
                world[new Cell(4, y, z)] = "test:stone";
            }
        }

        var said = new List<string>();
        var body = new FakeBody(world, new Cell(0, 64, 0)) { Protection = protection, Protected = c => c.X == 4 };
        await using var worker = new VoxelWorker(body, VoxelGame.For("test"), world.Map()) { Thought = said.Add };
        var target = new Vec3(8.5, 64, 0.5);

        var r = await worker.GoToAsync(target, 0.5, Ct);
        Assert.True(r.Success && body.Opened > 0, r.Message + string.Join("; ", body.Log.TakeLast(60)));
        Assert.Equal(thoughts, said.Count);

        // Desligado: não abre de jeito nenhum.
        var strict = new FakeBody(world, new Cell(0, 64, 20)) { Protection = protection, Protected = c => c.X == 4 };
        await using var no = new VoxelWorker(strict, VoxelGame.For("test"), world.Map()) { AllowBuildings = false };
        await no.GoToAsync(new Vec3(8.5, 64, 20.5), 0.5, Ct);
        Assert.Equal(0, strict.Opened);
    }

    /// <summary>Um corpo no mundo falso: faz o que o jogo faria com cada primitiva.</summary>
    private sealed class FakeBody(FakeWorld world, Cell feet) : IVoxelBody
    {
        public Cell Feet { get; private set; } = feet;
        public int Opened { get; private set; }
        public string Protection { get; init; } = "";
        public Func<Cell, bool> Protected { get; init; } = _ => false;

        /// <summary>Degrau não vale (o jogo recusa subir andando): só a torre tira do buraco.</summary>
        public bool NoSteps { get; init; }
        private int _blocks;
        public List<string> Log { get; } = [];

        public GameSession Session => null!;
        public string Id => "eu";
        public double Reach => 4.5;
        public bool CanPillar => true;

        public Task<EntityState?> StateAsync(CancellationToken ct) => Task.FromResult<EntityState?>(new EntityState { Ref = new EntityRef { Id = Id }, Position = Feet.Feet });

        public Task<BodyResult> BreakAsync(Cell cell, bool collect, CancellationToken ct) => BreakPathAsync(cell, false, ct);

        public Task<BodyResult> BreakPathAsync(Cell cell, bool allowBuilding, CancellationToken ct)
        {
            if (Protected(cell))
            {
                if (!allowBuilding)
                {
                    return Task.FromResult(new BodyResult(false, "protected", new Dictionary<string, Value> { ["protection"] = new() { StringValue = Protection } }));
                }

                Opened++;
            }

            Log.Add($"quebra {cell} {allowBuilding}");
            world[cell] = "test:air";
            _blocks++;
            return Task.FromResult(new BodyResult(true, null, new Dictionary<string, Value>()));
        }

        public Task<BodyResult> PlaceAsync(Cell cell, string block, string? face, CancellationToken ct)
        {
            Log.Add($"poe {cell} {face} de {Feet}");
            _blocks--;
            world[cell] = "test:cobblestone";
            if (cell == Feet)
            {
                Feet = cell.Up;
            }

            return Task.FromResult(new BodyResult(true, null, new Dictionary<string, Value>()));
        }

        public Task<BodyResult> WalkAsync(IReadOnlyList<Vec3> points, double arrive, CancellationToken ct)
        {
            foreach (var p in points.Select(p => Cell.Of(p)))
            {
                if ((NoSteps && p.Y > Feet.Y) || world[p] != "test:air" || world[p.Up] != "test:air" || world[p.Down] == "test:air")
                {
                    Log.Add($"travou {Feet} -> {p}");
                    return Task.FromResult(BodyResult.Fail("stuck"));
                }

                Log.Add($"anda {p}");
                Feet = p;
            }

            return Task.FromResult(new BodyResult(true, null, new Dictionary<string, Value>()));
        }

        public Task<InventoryState> InventoryAsync(CancellationToken ct)
        {
            var inv = new InventoryState { MainHand = new InventoryItem { Id = "test:iron_pickaxe", Count = 1 } };
            if (_blocks > 0)
            {
                inv.OffHand = new InventoryItem { Id = "test:cobblestone", Count = _blocks };
            }

            return Task.FromResult(inv);
        }

        public Task<BodyResult> CraftAsync(string item, int count, CancellationToken ct) => Task.FromResult(BodyResult.Fail("unsupported"));

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeWorld
    {
        private static readonly Dictionary<string, BlockInfo> Infos = new()
        {
            ["test:air"] = new BlockInfo { Id = "test:air", Passable = true, Replaceable = true, Hardness = 0 },
            ["test:stone"] = new BlockInfo { Id = "test:stone", Solid = true, Hardness = 1.5, Tool = "pickaxe", Tier = 1, Drop = "test:cobblestone" },
            ["test:cobblestone"] = new BlockInfo { Id = "test:cobblestone", Solid = true, Hardness = 2, Tool = "pickaxe", Tier = 1, Drop = "test:cobblestone" },
            ["test:hard"] = new BlockInfo { Id = "test:hard", Solid = true, Hardness = 3, Tool = "pickaxe", Tier = 2, Drop = "test:hard" },
            ["test:dirt"] = new BlockInfo { Id = "test:dirt", Solid = true, Hardness = 0.5, Tool = "shovel", Drop = "test:dirt" },
            ["test:lava"] = new BlockInfo { Id = "test:lava", Liquid = true, Dangerous = true, Hardness = 100 },
        };

        private readonly Dictionary<Cell, string> _changes = [];

        public string this[Cell c]
        {
            get => _changes.TryGetValue(c, out var id) ? id : c.Y > 63 ? "test:air" : c.Y == 63 ? "test:dirt" : c.Y >= 40 && c.Y < 56 ? "test:hard" : "test:stone";
            set => _changes[c] = value;
        }

        public VoxelMap Map() => new((min, max, _) => Task.FromResult(BlockRegion.From(Read(Cell.Of(min), Cell.Of(max)))));

        public BlocksResponse Read(Cell min, Cell max)
        {
            var r = new BlocksResponse
            {
                World = "teste",
                Origin = new Vec3(min.X, min.Y, min.Z),
                SizeX = max.X - min.X + 1,
                SizeY = max.Y - min.Y + 1,
                SizeZ = max.Z - min.Z + 1,
            };
            var index = new Dictionary<string, uint> { ["test:air"] = 0 };
            r.Palette.Add("test:air");
            r.Info.Add(Infos["test:air"]);
            for (var y = min.Y; y <= max.Y; y++)
            {
                for (var z = min.Z; z <= max.Z; z++)
                {
                    for (var x = min.X; x <= max.X; x++)
                    {
                        var id = this[new Cell(x, y, z)];
                        if (!index.TryGetValue(id, out var i))
                        {
                            i = (uint)r.Palette.Count;
                            index[id] = i;
                            r.Palette.Add(id);
                            r.Info.Add(Infos[id]);
                        }

                        r.Cells.Add(i);
                    }
                }
            }

            return r;
        }
    }
}
