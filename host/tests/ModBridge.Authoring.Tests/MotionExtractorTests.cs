using ModBridge.Authoring.Blender;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>Vídeo → animação contra o motor falso: motor antigo, modelo que falta, pedido inválido e cancelamento.</summary>
public sealed class MotionExtractorTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mb-movimento-");
    private readonly string _video;

    public MotionExtractorTests()
    {
        _video = Path.Combine(_folder.FullName, "correndo.mp4");
        File.WriteAllBytes(_video, [0]);
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private MotionExtractor Extractor(FakeMotor motor) => new(Path.Combine(_folder.FullName, "saida"), () => motor.AddressText);

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Extracts_from_the_path_saves_the_file_and_fetches_it_again()
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.ProtocolVersion = 9;

        var motion = await Extractor(motor).ExtractAsync(new MotionOrder(_video, StartSeconds: 1, Seconds: 2, PersonX: 0.25, PersonY: 0.5), _ => { }, Ct);

        Assert.True(File.Exists(motion.File));
        Assert.Equal("correndo", motion.Name);
        Assert.NotNull(MotionExtractor.ConfidenceWarning(motion.Confidence));
        var request = Assert.Single(motor.MotionRequests);
        Assert.Equal((_video, 0), (request.VideoCaminho, request.Video.Length));
        Assert.Equal((0.25f, 0.5f), (request.Pessoa.X, request.Pessoa.Y));
        Assert.Equal(motion.File, (await Extractor(motor).FetchAsync(motion.TaskId, Ct)).File);
        Assert.Single((await Extractor(motor).StatusAsync(Ct)).Ready);
    }

    [Fact]
    public async Task An_older_motor_asks_for_an_update_and_nothing_else_breaks()
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.ProtocolVersion = 8;

        var status = await Extractor(motor).StatusAsync(Ct);

        Assert.False(status.Supported);
        Assert.Contains("Atualize", status.Notice, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<AuthoringException>(() => Extractor(motor).ExtractAsync(new MotionOrder(_video), _ => { }, Ct));
        Assert.Contains("Atualize", error.Message, StringComparison.Ordinal);
        Assert.Empty(await motor.CreateClient().ListMotionModelsAsync(Ct));
    }

    [Fact]
    public async Task A_missing_model_points_to_the_models_screen()
    {
        await using var motor = await FakeMotor.StartAsync();
        (motor.ProtocolVersion, motor.MotionReady) = (9, false);

        Assert.Equal(MotionExtractor.MissingModel, (await Extractor(motor).StatusAsync(Ct)).Notice);
        var error = await Assert.ThrowsAsync<AuthoringException>(() => Extractor(motor).ExtractAsync(new MotionOrder(_video), _ => { }, Ct));
        Assert.Equal(MotionExtractor.MissingModel, error.Message);
    }

    [Fact]
    public async Task Invalid_orders_never_reach_the_motor()
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.ProtocolVersion = 9;
        var text = Path.Combine(_folder.FullName, "nota.txt");
        await File.WriteAllTextAsync(text, "x", Ct);
        MotionOrder[] orders =
        [
            new("correndo.mp4"), new(_video + ".mp4"), new(text), new(_video, StartSeconds: -1), new(_video, Seconds: double.NaN),
            new(_video, Smoothing: 2), new(_video, Fps: 500), new(_video, PersonX: 2, PersonY: 0),
        ];

        foreach (var order in orders)
        {
            await Assert.ThrowsAsync<AuthoringException>(async () => await Extractor(motor).ExtractAsync(order, _ => { }, Ct));
        }

        Assert.Empty(motor.MotionRequests);
    }

    [Fact]
    public async Task Cancelling_cancels_the_task_in_the_motor()
    {
        await using var motor = await FakeMotor.StartAsync();
        (motor.ProtocolVersion, motor.HoldMotion) = (9, true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Extractor(motor).ExtractAsync(new MotionOrder(_video), p =>
        {
            if (p.Fraction is not null)
            {
                stop.Cancel();
            }
        }, stop.Token));

        Assert.Equal("cancelada", (await motor.CreateClient().ListMotionTasksAsync(ct: Ct)).Single().State);
    }
}
