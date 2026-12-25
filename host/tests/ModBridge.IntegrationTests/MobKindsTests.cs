using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Categorias de criatura do Minecraft (<see cref="MobKinds"/>), sem bridge.</summary>
public sealed class MobKindsTests
{
    [Theory]
    [InlineData("minecraft:zombie", MobKinds.Hostil)]
    [InlineData("minecraft:skeleton", MobKinds.Hostil)]
    [InlineData("minecraft:creeper", MobKinds.Hostil)]
    [InlineData("minecraft:witch", MobKinds.Hostil)]
    [InlineData("minecraft:phantom", MobKinds.Hostil)]
    [InlineData("minecraft:drowned", MobKinds.Hostil)]
    [InlineData("minecraft:pillager", MobKinds.Hostil)]
    [InlineData("minecraft:ravager", MobKinds.Hostil)]
    [InlineData("minecraft:magma_cube", MobKinds.Hostil)]
    [InlineData("minecraft:wither_skeleton", MobKinds.Hostil)]
    [InlineData("minecraft:warden", MobKinds.Hostil)]
    [InlineData("minecraft:breeze", MobKinds.Hostil)]
    [InlineData("minecraft:bogged", MobKinds.Hostil)]
    [InlineData("minecraft:creaking", MobKinds.Hostil)]
    [InlineData("minecraft:parched", MobKinds.Hostil)]
    [InlineData("minecraft:frostbite", MobKinds.Hostil)]
    [InlineData("minecraft:enderman", MobKinds.Provocavel)]
    [InlineData("minecraft:zombified_piglin", MobKinds.Provocavel)]
    [InlineData("minecraft:piglin", MobKinds.Provocavel)]
    [InlineData("minecraft:wolf", MobKinds.Provocavel)]
    [InlineData("minecraft:bee", MobKinds.Provocavel)]
    [InlineData("minecraft:iron_golem", MobKinds.Provocavel)]
    [InlineData("minecraft:llama", MobKinds.Provocavel)]
    [InlineData("minecraft:polar_bear", MobKinds.Provocavel)]
    [InlineData("minecraft:panda", MobKinds.Provocavel)]
    [InlineData("minecraft:dolphin", MobKinds.Provocavel)]
    [InlineData("minecraft:goat", MobKinds.Provocavel)]
    [InlineData("minecraft:cow", MobKinds.Passivo)]
    [InlineData("minecraft:villager", MobKinds.Passivo)]
    [InlineData("minecraft:copper_golem", MobKinds.Passivo)]
    [InlineData("minecraft:player", MobKinds.Jogador)]
    [InlineData("modbridge:companion", MobKinds.Parceiro)]
    public void Category_ByType(string type, string expected)
    {
        Assert.Equal(expected, MobKinds.Category(type));
    }

    [Fact]
    public void Category_AcceptsShortAndUppercaseNames()
    {
        Assert.Equal(MobKinds.Hostil, MobKinds.Category("zombie"));
        Assert.Equal(MobKinds.Provocavel, MobKinds.Category("Minecraft:Enderman"));
        Assert.Equal("creeper", MobKinds.ShortName("minecraft:creeper"));
        Assert.Equal("modbridge:companion", MobKinds.ShortName("modbridge:companion"));
        Assert.Equal("minecraft:zombie", MobKinds.Normalize(" Zombie "));
    }

    [Fact]
    public void Category_UnknownOrNotACreature_IsNull()
    {
        Assert.Null(MobKinds.Category("minecraft:oak_boat"));
        Assert.Null(MobKinds.Category("minecraft:arrow"));
        Assert.Null(MobKinds.Category("algummod:dragao"));
        Assert.Null(MobKinds.Category(""));
        Assert.Null(MobKinds.Category((string?)null));
    }

    [Fact]
    public void Spider_IsProvocableByDayAndHostileAtNight()
    {
        Assert.Equal(MobKinds.Provocavel, MobKinds.Category("minecraft:spider", isNight: false));
        Assert.Equal(MobKinds.Hostil, MobKinds.Category("minecraft:spider", isNight: true));
        Assert.Equal(MobKinds.Hostil, MobKinds.Category("minecraft:cave_spider")); // sem saber: hostil
        Assert.True(MobKinds.IsHostile("minecraft:spider"));
        Assert.True(MobKinds.IsProvocable("minecraft:spider", isNight: false));
    }

    [Fact]
    public void Category_OfEntity_FallsBackToTags()
    {
        var modded = new EntityState { Ref = new EntityRef { Id = "x" }, Type = "algummod:dragao", Tags = { "npc", "hostile" } };
        var moddedPassive = new EntityState { Ref = new EntityRef { Id = "y" }, Type = "algummod:ovelha", Tags = { "npc", "passive" } };
        var vanilla = new EntityState { Ref = new EntityRef { Id = "z" }, Type = "minecraft:enderman", Tags = { "npc", "hostile" } };

        Assert.Equal(MobKinds.Hostil, MobKinds.Category(modded));
        Assert.Equal(MobKinds.Passivo, MobKinds.Category(moddedPassive));
        Assert.Equal(MobKinds.Provocavel, MobKinds.Category(vanilla)); // o tipo vale mais que o marcador do jogo
    }

    [Fact]
    public void Lists_DoNotOverlap()
    {
        Assert.Empty(MobKinds.HostileTypes.Intersect(MobKinds.ProvocableTypes));
        Assert.Empty(MobKinds.HostileTypes.Intersect(MobKinds.PassiveTypes));
        Assert.Empty(MobKinds.ProvocableTypes.Intersect(MobKinds.PassiveTypes));
        Assert.Empty(MobKinds.DaylightNeutral.Intersect(MobKinds.HostileTypes.Concat(MobKinds.ProvocableTypes)));
    }
}
