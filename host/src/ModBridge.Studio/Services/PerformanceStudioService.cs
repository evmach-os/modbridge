using System.IO;
using System.Text.Json;
using ModBridge.Runtime;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>O que a tela Desempenho mostra ao abrir.</summary>
internal sealed record PerformanceStateDto(bool Recording, bool RegisterOn, bool HasRegister);

internal sealed record PerformanceKeptDto(string Id, JsonElement Result);

internal sealed record PerformanceRecordDto(JsonElement? Result, string? Error);

internal sealed record PerformanceTextDto(string? Text);

internal sealed record PerformanceSwitchParams(bool On);

internal sealed record PerformanceIdParams(string Id);

/// <summary>A tela Desempenho (<c>performance/*</c>): quem mede é o <c>modbridge medir</c>, num processo à parte.</summary>
internal sealed class PerformanceStudioService : IDisposable
{
    private readonly PerformanceFiles _files = new();
    private readonly PerformanceMeter _meter;

    public PerformanceStudioService(JsonRpcHost rpc, IStudioShell shell, Func<string?> control)
    {
        JsonElement? result = null;
        _meter = new PerformanceMeter(
            (line, recording) =>
            {
                if (line.TryGetProperty("kind", out var kind) && kind.ValueEquals("result"))
                {
                    result = line;
                    return;
                }

                rpc.Notify("performance/now", line);
            },
            (recording, error) =>
            {
                rpc.Notify("performance/ended", new PerformanceRecordDto(recording ? result : null, error));
                result = null;
            },
            control: control);
        rpc.Handle<PerformanceStateDto>("performance/state", _ => Task.FromResult(State()));
        rpc.Handle<PerformanceStateDto>("performance/live", ct => ThenAsync(_meter.StartAsync(recording: false, ct)));
        rpc.Handle<PerformanceStateDto>("performance/leave", _ => ThenAsync(StopLiveAsync()));
        rpc.Handle<PerformanceStateDto>("performance/record", ct => ThenAsync(_meter.StartAsync(recording: true, ct)));
        rpc.Handle<PerformanceStateDto>("performance/stop", _ => ThenAsync(_meter.StopAsync()));
        rpc.Handle<IReadOnlyList<PerformanceKeptDto>>("performance/history", ct => Task.Run<IReadOnlyList<PerformanceKeptDto>>(
            () => _files.Kept().Select(k => new PerformanceKeptDto(k.Id, k.Result)).ToList(), ct));
        rpc.Handle<PerformanceIdParams, PerformanceStateDto>("performance/forget", (p, _) =>
        {
            _files.Forget(p.Id);
            return Task.FromResult(State());
        });
        rpc.Handle<PerformanceSwitchParams, PerformanceStateDto>("performance/register", (p, _) =>
        {
            _files.RegisterOn = p.On;
            return Task.FromResult(State());
        });
        rpc.Handle<PerformanceTextDto>("performance/today", _ => Task.FromResult(new PerformanceTextDto(_files.ReadRegister(DateTime.Now))));
        rpc.Handle<PerformanceStateDto>("performance/folder", _ =>
        {
            Directory.CreateDirectory(_files.Directory);
            shell.RevealInExplorer(_files.RegisterOf(DateTime.Now) ?? _files.Directory);
            return Task.FromResult(State());
        });
    }

    private PerformanceStateDto State() => new(_meter.Recording, _files.RegisterOn, _files.RegisterOf(DateTime.Now) is not null);

    private async Task<PerformanceStateDto> ThenAsync(Task work)
    {
        await work;
        return State();
    }

    /// <summary>A tela saiu, ou a janela fechou: o ao vivo para, e uma gravação continua.</summary>
    public Task StopLiveAsync() => _meter.StopAsync(onlyLive: true);

    public void Dispose() => _meter.Dispose();
}
