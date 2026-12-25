using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Protocolo 1.5 (CONTRACTS §18) sem bridge: a versão do SDK.</summary>
public sealed class CompanionRenameUnitTests
{
    [Fact]
    public void ProtocolInfo_IsProtocol15OrNewer()
    {
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 5, $"o SDK deveria falar o protocolo 1.5 ou mais novo (fala 1.{ProtocolInfo.Minor})");
    }
}

/// <summary>
/// Protocolo 1.5 contra o bridge real com o mock (sessão <c>mock-1</c>): a ação <c>rename</c> do companheiro
/// (<see cref="CompanionApi.RenameAsync"/>) e o nome no <c>ListCompanions</c>. Cada teste cria o seu companheiro e o
/// remove no fim.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class CompanionRenameTests
{
    private readonly BridgeFixture _bridge;

    public CompanionRenameTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rename_ChangesTheNameInListCompanions()
    {
        var companions = Bridge.Session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Nome", ct: Ct);
        try
        {
            Assert.Equal("Teste Nome", (await companions.TryGetAsync(companion.Id, Ct))?.Name);

            var reply = await companions.RenameAsync(companion.Id, "Nova", Ct);
            Assert.Equal(ResultCode.Ok, reply.Code);
            Assert.Equal("rename", reply.Data["action"].AsString());
            Assert.Equal("Nova", reply.Data["name"].AsString());
            Assert.Equal("Nova", (await companions.TryGetAsync(companion.Id, Ct))?.Name);

            // Espaços nas pontas são aparados pelo SDK.
            reply = await companions.RenameAsync(companion.Id, "  Órion (Pedro)  ", Ct);
            Assert.Equal("Órion (Pedro)", reply.Data["name"].AsString());
            Assert.Equal("Órion (Pedro)", (await companions.TryGetAsync(companion.Id, Ct))?.Name);
        }
        finally
        {
            await companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Rename_LongNameIsInvalid_AndEmptyRemovesTheName()
    {
        var companions = Bridge.Session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Nome Longo", ct: Ct);
        try
        {
            await companions.RenameAsync(companion.Id, "Kai", Ct);

            // Mais de 32 caracteres: INVALID_ARGUMENT e o nome não muda.
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => companions.RenameAsync(companion.Id, new string('x', 33), Ct));
            Assert.Equal("Kai", (await companions.TryGetAsync(companion.Id, Ct))?.Name);

            // 32 cabem.
            var longest = new string('y', 32);
            await companions.RenameAsync(companion.Id, longest, Ct);
            Assert.Equal(longest, (await companions.TryGetAsync(companion.Id, Ct))?.Name);

            // Vazio tira o nome.
            var reply = await companions.RenameAsync(companion.Id, string.Empty, Ct);
            Assert.Equal(string.Empty, reply.Data["name"].AsString());
            Assert.Equal(string.Empty, (await companions.TryGetAsync(companion.Id, Ct))?.Name);

            // Companheiro que não existe.
            await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => companions.RenameAsync("nao-existe", "Kai", Ct));
        }
        finally
        {
            await companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }
}
