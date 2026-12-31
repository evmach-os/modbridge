using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

// O convidado só vê os inimigos que existem no host (§26.3.3).
public sealed partial class PlayTests
{
    private static readonly CoopSupport s_confirms = new(WholeMap: true, Confirmed: true);

    private static bool Knows(CoopRequest r, string place, string enemy) => r.Confirmed is { Enabled: true } c && c.Places.Contains(place) && c.EntityIds.Contains(enemy);

    [Fact]
    public async Task CopiesAreBornOneByOne_AndTheNearestGoesFirst()
    {
        await using var party = await Party.OpenAsync(new());
        await party.Until(() => party[2].Requests.Count(r => r.Guard?.EntityId.StartsWith("boneco-", StringComparison.Ordinal) == true) == 2, "os corpos dos amigos");
        var slow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        party[2].SlowBirth = slow;
        void Add(string name, double x) => party.Enemy(name, experience: 0, guests: false, set: (e, _) =>
        {
            e.Position = new Vec3(x, 0, 0);
            e.Extra["record"] = Value.From(name);
        });
        string[] Made() => [.. party[2].Requests.Where(r => r.PuppetSpawn is { } s && !CoopKeys.IsPerson(s.Key)).Select(r => r.PuppetSpawn.Base)];

        Add("primeiro", 30);
        await party.Until(() => Made().Length == 1, "o primeiro pedido");
        Add("longe", 25);
        Add("perto", 4);
        Add("meio", 12);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.Equal(["primeiro"], Made());
        slow.SetResult();
        await party.Until(() => Made().Length == 4, "todas as cópias");
        Assert.Equal(["primeiro", "perto", "meio", "longe"], Made());
    }

    [Fact]
    public async Task Confirmed_APlaceIsToldOnlyAfterItsEnemies_AndFirstAsComing()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party.Enemy("lobo", experience: 0);
        party[1].Places = ["vila"];
        await party.Until(() => party[2].Did(r => r.Confirmed is { Enabled: true } c && c.Coming.Contains("vila")), "o lugar chegando");
        Assert.False(party[2].Did(r => r.Confirmed?.Places.Count > 0));
        await party.Until(() => party[2].Did(r => Knows(r, "vila", "lobo")), "o lugar e o inimigo dele");
        Assert.DoesNotContain(party[2].Requests, r => r.Confirmed is { } c && c.Places.Count > 0 && c.EntityIds.Count == 0);
        Assert.False(party[1].Did(r => r.Confirmed is not null), "o host não esconde nada");

        // Um inimigo novo do host é confirmado antes de ser ligado.
        party.Enemy("urso", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "urso"), "o urso ligado");
        var all = party[2].Requests.ToList();
        Assert.True(all.FindIndex(r => Knows(r, "vila", "urso")) < all.FindIndex(r => r.PuppetBind?.EntityId == "urso"));

        // O host saiu dali.
        party[1].Places = [];
        await party.Until(() => party[2].Requests.Last(r => r.Confirmed is not null).Confirmed.Places.Count == 0, "o lugar fechado");
    }

    [Fact]
    public async Task Confirmed_WhenTheHostFalls_EverythingReturnsAtOnce()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        party.HostReady(2, false);
        await party.Until(() => party[2].Requests.Last(r => r.Confirmed is not null).Confirmed.Enabled == false, "tudo de volta");
        party.HostReady(2, true);
        await party.Until(() => party[2].Requests.Last(r => r.Confirmed is not null).Confirmed.Places.Contains("vila"), "de novo");
    }

    [Fact]
    public async Task Confirmed_WithTheHostDead_TheGuestLeads_AndItsWavesReachHimWhenHeReturns()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms with { Respawn = true });
        CoopConfirmed Said() => party[2].Requests.Last(r => r.Confirmed is not null).Confirmed;
        party.Enemy("lobo", experience: 0);
        party[1].Places = ["vila"];
        await party.Until(() => party[2].Did(r => Knows(r, "vila", "lobo")), "o lugar");
        Assert.False(Said().Leads);

        // Ele morre e fica assistindo: o jogo dele já não diz nada, nem os inimigos.
        party[1].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa"));
        await party.Until(() => Said().Leads, "a fase é da Bia");
        party[1].Places = [];
        party[1].Away = "lobo";
        await party.Until(() => Said() is { Enabled: true, Leads: true } c && c.EntityIds.Count == 0, "a lista vazia não apaga nada");

        // Uma onda nova: pedida ao host, que a faz nascer assim que pode.
        party[2].Emit(EventTypes.CoopStray, "onda", "jogador");
        await party.Until(() => party[1].Did(r => r.Summon?.EntityId == "onda"), "o pedido no host");
        party.Enemy("onda", experience: 0);
        party[1].Places = ["vila"];
        party[1].Away = "";
        party[1].Emit(EventTypes.CoopReturned, "jogador", "");
        await party.Until(() => Said() is { Leads: false } c && c.Places.Contains("vila") && c.EntityIds.Contains("onda") && c.EntityIds.Contains("lobo"), "ele voltou, com todos");
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "onda"), "a onda é uma só");

        // Nada some nem se duplica, em nenhum dos dois jogos.
        await Task.Delay(5000, TestContext.Current.CancellationToken);
        Assert.False(party[1].Did(r => r.Confirmed is not null));
        foreach (var game in new[] { party[1], party[2] })
        {
            Assert.False(game.Did(r => r.PuppetSpawn is { } s && !CoopKeys.IsPerson(s.Key)), "nenhuma cópia");
        }

        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetBind?.EntityId == "onda"));
        Assert.Equal(1, party[1].Requests.Count(r => r.Share?.EntityId == "onda" && r.Share.Every == 1));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Confirmed_AnOldVersion_OnEitherSide_HidesNothing(bool host, bool guest)
    {
        await using var party = await Party.OpenAsync(new(), s_confirms, p =>
        {
            p[1].Places = ["vila"];
            p[1].Old = !host;
            p[2].Old = !guest;
        });
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado como antes");
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.Confirmed is not null));
    }

    [Fact]
    public async Task Stray_IsBornAtTheHost_OrRefusedToWhoAsked()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        party[1].Beaten = "morto";
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        party[2].Emit(EventTypes.CoopStray, "lobo", "jogador");
        await party.Until(() => party[1].Did(r => r.Summon?.EntityId == "lobo"), "o pedido no host");
        party[2].Emit(EventTypes.CoopStray, "morto", "jogador");
        await party.Until(() => party[2].Did(r => r.Confirmed?.Refused.Contains("morto") == true), "a recusa");
        Assert.False(party[2].Did(r => r.Confirmed?.Refused.Contains("lobo") == true));
        Assert.False(party[3].Did(r => r.Confirmed?.Refused.Contains("morto") == true));
    }

    [Fact]
    public async Task EnemyOnlyTheHostHas_IsCalledHereByItsNumber_AndOnlyThenCopied()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[2].Away = "lobo";
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.Summon?.EntityId == "lobo"), "o do mapa chamado");
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
        party[2].Away = "";
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "ligado assim que nasce");

        // O que nasceu na partida do host não tem ficha aqui: é uma cópia, na hora.
        party.Enemy("criado", experience: 0, guests: false, set: (e, _) => e.Extra["dynamic"] = Value.From(true));
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(1)), "a cópia");
        Assert.False(party[2].Did(r => r.Summon?.EntityId == "criado"));
        Assert.False(party[2].Did(r => r.Confirmed?.EntityIds.Contains("criado") == true));
        Assert.All(party[2].Requests.Where(r => r.Summon is not null), r => Assert.Equal("lobo", r.Summon.EntityId));
    }

    // O chefe do lago nasce a 86 m do barco: esperar que ele chegue perto é nunca o ter.
    [Fact]
    public async Task AnEnemyFarAway_IsCalledByItsNumber_AndNeverCopied()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[2].Away = "chefe";
        party.Enemy("chefe", experience: 0, set: (e, _) => e.Position = new Vec3(90, 0, 0));
        await party.Until(() => party[2].Did(r => r.Summon?.EntityId == "chefe"), "o de longe chamado");
        await Task.Delay(4000, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
        party[2].Away = "";
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "chefe"), "ligado assim que nasce");
    }

    [Fact]
    public async Task TheSheetOfAnEnemy_GoesBothWays_AndAnOldOneGoesWithout()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        party[2].Emit(EventTypes.CoopStray, "aranha", "jogador", ("birth", Sheet(30, "role:7")));
        await party.Until(() => party[1].Did(r => r.Summon?.EntityId == "aranha"), "o pedido no host");
        party[2].Emit(EventTypes.CoopStray, "torta", "jogador", ("birth", Sheet(double.NaN, "")));
        party[2].Emit(EventTypes.CoopStray, "antiga", "jogador");
        await party.Until(() => party[1].Did(r => r.Summon?.EntityId == "torta") && party[1].Did(r => r.Summon?.EntityId == "antiga"), "os outros dois");
        CoopSummon At(uint game, string id) => party[game].Requests.First(r => r.Summon?.EntityId == id).Summon;
        var expected = new CoopBirth { Position = new Vec3(30, 1, 4), Yaw = 90, Place = "vila", Sheet = "role:7" };
        Assert.Equal(expected, At(1, "aranha").Birth);
        Assert.Null(At(1, "torta").Birth);
        Assert.Null(At(1, "antiga").Birth);

        // E no outro sentido: o que só o host tem.
        party[2].Away = "lobo";
        party.Enemy("lobo", experience: 0, set: (e, _) => e.Extra["birth"] = Sheet(30, "role:7"));
        await party.Until(() => party[2].Did(r => r.Summon?.EntityId == "lobo"), "o do host chamado");
        Assert.Equal(expected, At(2, "lobo").Birth);
    }

    [Fact]
    public async Task ARefusal_EndsWhenTheHostLoadsASaveWhereHeLives()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        party[1].Beaten = "lobo";
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        bool Refused() => party[2].Requests.Last(r => r.Confirmed is not null).Confirmed.Refused.Contains("lobo");
        party[2].Emit(EventTypes.CoopStray, "lobo", "jogador");
        await party.Until(Refused, "a recusa");
        party[1].Beaten = "";
        party[2].Emit(EventTypes.CoopStray, "lobo", "jogador");
        await party.Until(() => !Refused(), "a recusa retirada");
    }

    [Fact]
    public async Task AnEnemyWhoCannotBeBornYet_IsCalledAgain()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[2].Away = "lobo";
        party[2].Waiting = "lobo";
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Requests.Count(r => r.Summon?.EntityId == "lobo") >= 2, "chamado de novo");
        party[2].Away = "";
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "ligado assim que nasce");
    }

    [Fact]
    public async Task AWaitingEnemy_IsToldOnlyWhenHeComesOut_AndTheGuestsCallGetsThrough()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        void Wait(EntityState e, bool host)
        {
            e.World = "";
            e.Extra["waiting"] = Value.From(true);
        }

        var one = party.Enemy("armario", experience: 0, set: Wait);
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.Confirmed?.EntityIds.Contains("armario") == true || r.PuppetBind?.EntityId == "armario"));

        // Saiu no jogo da Bia: o pedido chega ao jogo do host, e só então ele é dos dois.
        party[2].Emit(EventTypes.CoopStray, "armario", "jogador");
        await party.Until(() => party[1].Did(r => r.Summon is { EntityId: "armario", Fell: false }), "o pedido no host");
        one.World = "mapa";
        one.Extra.Remove("waiting");
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "armario"), "ligado");
    }

    [Fact]
    public async Task AnEnemyWhoFellHereFirst_FallsAtTheHost_AndGetsNoCopy()
    {
        await using var party = await Party.OpenAsync(new(), s_confirms);
        party[1].Places = ["vila"];
        await party.Until(() => party[2].Did(r => r.Confirmed?.Places.Contains("vila") == true), "o lugar");
        party[2].Emit(EventTypes.CoopStray, "lobo", "jogador", ("fell", Value.From(true)));
        await party.Until(() => party[1].Did(r => r.Summon is { EntityId: "lobo", Fell: true }), "a morte no host");

        // O host acaba de anunciá-lo vivo, e aqui só há o corpo.
        var one = party.Enemy("lobo", experience: 0, set: (e, host) => e.Alive = host);
        await party.Until(() => party[2].Did(r => r.Confirmed?.EntityIds.Contains("lobo") == true), "anunciado");
        party[2].Emit(EventTypes.CoopStray, "lobo", "jogador", ("fell", Value.From(true)));
        await party.Until(() => party[1].Requests.Count(r => r.Summon is { EntityId: "lobo", Fell: true }) >= 2, "vale também para quem já é da sala");
        one.Health = 0;
        one.Alive = false;
        await Task.Delay(2500, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
    }

    private static Value Sheet(double x, string rest)
    {
        var list = new ValueList();
        list.Values.AddRange([Value.From(x), Value.From(1.0), Value.From(4.0), Value.From(90.0), Value.From("vila"), Value.From(rest)]);
        return new Value { ListValue = list };
    }

    private sealed partial class Game
    {
        /// <summary>Os lugares que este jogo tem carregados.</summary>
        public volatile string[] Places = [];

        /// <summary>Um conector de antes desta regra.</summary>
        public bool Old { get; set; }

        /// <summary>Quem este jogo já derrotou.</summary>
        public string Beaten { get; set; } = "";

        /// <summary>De quem a cena está desligada aqui.</summary>
        public string Waiting { get; set; } = "";

        private WorldState WithPlaces(WorldState world)
        {
            if (About.Support.Confirmed)
            {
                var list = new ValueList();
                list.Values.AddRange(Places.Select(p => Value.From(p)));
                world.Extra["places"] = new Value { ListValue = list };
            }

            return world;
        }

        private void Summon(CoopRequest request, CommandReply reply)
        {
            if (request.Summon is { } summon && summon.EntityId == Beaten)
            {
                reply.Data["refused"] = Value.From(true);
            }

            if (request.Summon is { } wait && wait.EntityId == Waiting)
            {
                reply.Data["waiting"] = Value.From(true);
            }
        }
    }
}
