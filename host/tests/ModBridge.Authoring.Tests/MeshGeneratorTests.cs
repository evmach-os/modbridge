using ModBridge.Authoring.Blender;
using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>As portas da geração 3D (aceite, gasto, pessoas) e o cancelamento, contra o motor falso.</summary>
public sealed class MeshGeneratorTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mb-malha-");

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private MeshGenerator Generator(FakeMotor motor) => new(_folder.FullName, () => motor.AddressText);

    private static readonly MeshOrder s_paid = new("tripo", Prompt: "caneca azul", PaidConfirmed: true, ShownCost: new Llm3DCost(null, 0.40, "tabela"));

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Local_needs_neither_consent_nor_confirmation_and_saves_the_file()
    {
        await using var motor = await FakeMotor.StartAsync();
        var mesh = await Generator(motor).GenerateAsync(new MeshOrder("local", Image: [1, 2]), _ => { }, Ct);

        Assert.True(File.Exists(mesh.File));
        Assert.Single((await Generator(motor).StatusAsync(Ct)).Ready);
        Assert.Equal(mesh.File, (await Generator(motor).FetchAsync(mesh.TaskId, Ct)).File);
        Assert.Single(motor.MeshRequests); // buscar não gera de novo
    }

    [Fact]
    public async Task Refining_makes_a_new_piece_and_keeps_the_original()
    {
        await using var motor = await FakeMotor.StartAsync();
        var generator = Generator(motor);
        var first = await generator.GenerateAsync(new MeshOrder("local", Image: [1, 2]), _ => { }, Ct);

        var better = await generator.RefineAsync(first.TaskId, _ => { }, Ct);

        Assert.NotEqual(first.File, better.File);
        Assert.Equal("trellis2-1024", better.Model);
        var ready = (await generator.StatusAsync(Ct)).Ready;
        Assert.Equal([(better.TaskId, false, true), (first.TaskId, true, false)], ready.Select(t => (t.Id, t.CanRefine, t.IsRefined)));
        await Assert.ThrowsAnyAsync<Exception>(() => generator.RefineAsync(better.TaskId, _ => { }, Ct));
    }

    [Fact]
    public async Task Optimizing_makes_a_light_piece_that_keeps_the_credits_of_the_original()
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.OnlineAccepted = true;
        var generator = Generator(motor);
        var paid = await generator.GenerateAsync(s_paid, _ => { }, Ct);

        var light = await generator.OptimizeAsync(paid.TaskId, Llm3DUse.Near, _ => { }, Ct);

        Assert.Equal((Llm3DUse.Near, true, 293_512L), (light.Optimization!.Use, light.Optimization.Reached, light.Optimization.TrianglesBefore));
        Assert.Equal(("Gerado com tripo", "termos de tripo"), light.Origin());
        Assert.Equal([false, true], (await generator.StatusAsync(Ct)).Ready.Select(t => t.CanOptimize));
        await Assert.ThrowsAnyAsync<Exception>(() => generator.OptimizeAsync(light.TaskId, Llm3DUse.Far, _ => { }, Ct));

        var own = await generator.OptimizeFileAsync(paid.File, "espada", Llm3DUse.Normal, _ => { }, Ct);
        Assert.Equal("a do arquivo original", own.Origin().License);
    }

    [Fact]
    public async Task Paid_needs_the_current_consent_the_confirmation_and_the_price_that_was_shown()
    {
        await using var motor = await FakeMotor.StartAsync();
        var generator = Generator(motor);

        // Quem aceitou só a versão 1 chega aqui como não aceito.
        await Assert.ThrowsAsync<OnlineConsentException>(() => generator.GenerateAsync(s_paid, _ => { }, Ct));
        motor.OnlineAccepted = true;
        await Assert.ThrowsAsync<AuthoringException>(() => generator.GenerateAsync(s_paid with { PaidConfirmed = false }, _ => { }, Ct));
        await Assert.ThrowsAsync<AuthoringException>(() => generator.GenerateAsync(s_paid with { ShownCost = null }, _ => { }, Ct));
        motor.MeshUsd = 0.50;
        var changed = await Assert.ThrowsAsync<AuthoringException>(() => generator.GenerateAsync(s_paid, _ => { }, Ct));
        Assert.Contains("0,50", changed.Message, StringComparison.Ordinal);
        Assert.Empty(motor.MeshRequests);

        motor.MeshUsd = 0.40;
        Assert.Equal(0.40, (await generator.GenerateAsync(s_paid, _ => { }, Ct)).Cost!.Usd);
        Assert.Single(motor.MeshRequests);
    }

    [Fact]
    public async Task Cancelling_cancels_the_task_in_the_motor_and_tells_about_the_charge()
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.OnlineAccepted = motor.HoldMesh = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Generator(motor).GenerateAsync(s_paid, p =>
        {
            if (p.Fraction is not null)
            {
                stop.Cancel();
            }
        }, stop.Token));

        Assert.Contains("pode cobrar", error.Message, StringComparison.Ordinal);
        Assert.Equal("cancelada", (await motor.CreateClient().List3DTasksAsync(ct: Ct)).Single().State);
    }

    [Theory]
    [InlineData("caneca de cerâmica azul", true)]
    [InlineData("escudo com o rosto de um leão", true)]
    [InlineData("chapéu de homem", true)]
    [InlineData("mulher de vestido", false)]
    [InlineData("a naked statue", false)]
    [InlineData("boneca de criança", false)]
    public void Only_objects(string prompt, bool allowed)
    {
        var error = Record.Exception(() => MeshGenerator.CheckObject(prompt));
        Assert.Equal(allowed, error is null);
    }
}
