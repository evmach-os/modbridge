using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

// O aliado que o jogo dá a quem joga, e os golpes nos inimigos, com três jogadores.
public sealed partial class PlayTests
{
    private static readonly CoopSupport WithAllies = new(Allies: true);

    private static void Ally(Party party, string[] ids)
    {
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i].Length > 0)
            {
                party.Games[i].Npcs.Add(AllyOf(ids[i]));
            }
        }
    }

    private static EntityState AllyOf(string id)
    {
        var e = new EntityState { Ref = new EntityRef { Id = id }, Type = "moça", Name = "Ana", Position = new Vec3(3, 0, 0), Health = 60, MaxHealth = 60, Alive = true, World = "mapa" };
        e.Tags.Add([EntityTags.Npc, EntityTags.Ally]);
        return e;
    }

    private static bool Told(Game game, string action, string text) =>
        game.Did(r => r.PuppetAction is { } a && a.Key == CoopKeys.Ally(0) && a.Action == action && a.Hand == text);

    [Fact]
    public async Task Ally_IsOneForAll_AndIsNeverMadeTwice()
    {
        await using var party = await Party.OpenAsync(new(), WithAllies);
        // Na Bia o número é outro; no Caio ela ainda não existe.
        Ally(party, ["ana", "ana-2", ""]);
        await party.Until(() => party[2].Did(r => r.PuppetBind is { EntityId: "ana-2" } b && b.Key == CoopKeys.Ally(0)), "a mesma aliada na Bia");
        await party.Until(() => party[2].Did(r => r.Guard is { EntityId: "ana-2", Enabled: true }), "a vida é a do host");
        Assert.True(party[1].Did(r => r.Share is { EntityId: "ana", Every: 1 } s && s.Key == CoopKeys.Ally(0)));
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(party[3].Did(r => r.PuppetBind is not null || r.PuppetSpawn?.Key == CoopKeys.Ally(0)));

        // A área carregou no jogo dele, e o estado que ele perdeu vem junto.
        party[1].Emit(EventTypes.CoopAction, "ana", "", ("action", "ally"), ("hand", "carried near"));
        await party.Until(() => Told(party[2], "ally", "carried near"), "levada, na Bia");
        await party.Until(() => party.Games.All(g => g.Notices.Contains("Um inimigo está levando Ana: derrube-o!")), "o aviso a todos");
        party[3].Npcs.Add(AllyOf("ana"));
        await party.Until(() => Told(party[3], "ally", "carried near"), "levada, no Caio");
        party[1].Emit(EventTypes.CoopAction, "ana", "", ("action", "ally"), ("hand", "following near"));
        await party.Until(() => party.Games.All(g => g.Notices.Contains("Ana está a salvo.")), "o resgate");

        // Quem hospeda foi para onde ela não está: nos outros ela volta a ser do jogo.
        party[1].Away = "ana";
        await party.Until(() => party[2].Did(r => r.PuppetRemove?.Key == CoopKeys.Ally(0)) && party[2].Did(r => r.Guard is { EntityId: "ana-2", Enabled: false }), "solta na Bia");
        party[1].Away = "";
        await party.Until(() => party[2].Requests.Count(r => r.PuppetBind?.EntityId == "ana-2") == 2, "e volta a ser uma só");
    }

    [Fact]
    public async Task Ally_TakesOrdersFromEveryone()
    {
        await using var party = await Party.OpenAsync(new(), WithAllies);
        Ally(party, ["ana", "ana", "ana"]);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "ana") && party[3].Did(r => r.PuppetBind?.EntityId == "ana"), "a aliada ligada");
        party[2].Emit(EventTypes.CoopAction, "ana", "", ("action", "order"), ("hand", "away"));
        await party.Until(() => Told(party[1], "order", "away"), "a ordem da Bia");
        party[3].Emit(EventTypes.CoopAction, "ana", "", ("action", "order"), ("hand", "near"));
        await party.Until(() => Told(party[1], "order", "near"), "a do Caio");
        party[3].Emit(EventTypes.CoopAction, "ana", "", ("action", "order"), ("hand", "voar"));
        party[3].Emit(EventTypes.CoopAction, "ana", "", ("action", "ally"), ("hand", "dead -"));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(2, party[1].Requests.Count(r => r.PuppetAction is not null));
        Assert.False(Told(party[2], "ally", "dead -"), "só o host diz como ela está");
        Assert.False(party[2].Did(r => r.PuppetAction?.Action == "order"));
    }

    [Fact]
    public async Task Ally_OfAGameThatDoesNotShareIt_StaysOfEachOne()
    {
        await using var party = await Party.OpenAsync(new());
        Ally(party, ["ana", "ana", "ana"]);
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado");
        Assert.False(party[1].Did(r => r.Share?.EntityId == "ana"));
        Assert.False(party[2].Did(r => r.PuppetBind?.EntityId == "ana"));
    }

    [Fact]
    public async Task Hits_OnManyAtOnce_AllCount()
    {
        await using var party = await Party.OpenAsync(new());
        var ids = Enumerable.Range(0, 30).Select(n => $"lobo{n}").ToList();
        foreach (var id in ids)
        {
            party.Enemy(id, experience: 0);
        }

        await party.Until(() => ids.All(id => party[2].Did(r => r.PuppetBind?.EntityId == id)), "os inimigos ligados");
        // Uma granada acerta todos, duas vezes no mesmo segundo.
        foreach (var id in ids.Concat(ids))
        {
            party[2].Emit(EventTypes.CoopHit, id, "jogador", ("amount", 5.0), ("cause", "hit"));
        }

        await party.Until(() => ids.All(id => party[1].Requests.Where(r => r.Life?.EntityId == id).Sum(r => r.Life.Damage) == 10), "todos os golpes no host");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(300, party[1].Requests.Where(r => r.Life is not null).Sum(r => r.Life.Damage));
    }

    [Fact]
    public async Task Hits_OnTheDead_DoNotCount()
    {
        await using var party = await Party.OpenAsync(new());
        var wolf = party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo") && party[3].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado");
        (wolf.Alive, wolf.Health) = (false, 0);
        await party.Until(() => party[2].Did(r => r.Life is { Dead: true }) && party[3].Did(r => r.Life is { Dead: true }), "morto em todos");
        party[2].Emit(EventTypes.CoopHit, "lobo", "jogador", ("amount", 5.0), ("cause", "hit"));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(party[1].Did(r => r.Life?.Damage > 0));
    }
}
