using ModBridge.Coop.Meeting;
using ModBridge.Coop.Rules;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class LinkDiaryTests
{
    [Fact]
    public void NothingPrivate_GetsIn()
    {
        var diary = new LinkDiary();
        foreach (var secret in new[] { "203.0.113.7:47810", "2001:db8::1", "[2001:db8::1]:47810", "https://servico.exemplo/jogo#c.x", "modbridge://convite/x", "MB1-abc", "abcdefghijklmnopqrstuv0123", InviteLink.KeyText([.. Enumerable.Range(1, 16).Select(n => (byte)(n * 15))]) })
        {
            diary.Add($"falhou em {secret} agora");
        }

        var text = diary.Write("0.8.0", "jogo", null, null);
        Assert.Equal(1, text.Split("falhou em (oculto) agora").Length - 1); // iguais em seguida viram um só
        Assert.DoesNotContain("falhou em 2", text);
        diary.Add("endereço visto de fora: IPv4 sim, IPv6 não; sinal do outro lado: não; servidor de passagem: não respondeu");
        Assert.Contains("IPv6 não; sinal do outro lado: não; servidor de passagem: não respondeu", diary.Write("0.8.0", "", null, null));
    }

    [Fact]
    public void EachFriend_ByNumber_WithThePath()
    {
        CoopPlayerView P(uint id, string path, bool six) => new(id, $"Nome{id}", false, false, true, 42, 0.015, 1, false, true, "", "", false) { Path = path, Ipv6 = six, Stage = CoopStage.Closed, Playing = false };
        var room = new CoopView(true, "MB1-segredo", 47810, [P(2, "Direct", true), P(3, "Direct", false), P(4, "Relay", false) with { Stage = CoopStage.World, Playing = true }, P(5, "Direct", false) with { Stage = CoopStage.World, Problem = "versão" }], new CoopOptions(), [], [], [], [], true, null, null, 4);
        var text = new LinkDiary().Write("0.8.0", "jogo", room, null);
        Assert.Contains("Participante 2: direto IPv6, ping 42 ms, perda 1.5%, jogo fechado, fora da partida", text);
        Assert.Contains("no mundo, na partida", text);
        Assert.Contains("no mundo, fora da partida: os jogos não estão iguais", text);
        Assert.Contains("Participante 3: direto IPv4", text);
        Assert.Contains("Participante 4: servidor de passagem", text);
        Assert.DoesNotContain("Nome", text);
        Assert.DoesNotContain("segredo", text);
    }
}
