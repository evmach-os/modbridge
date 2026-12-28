using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Runtime.Diagnostics;
using ModBridge.Runtime.Listening;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

internal sealed record DiagnosticItemDto(string Id, string Group, string Level, string Title, string Text, string? Fix, string? FixLabel);

/// <summary><c>diagnostics/run</c>: os itens e os arquivos que o relatório teria (a prévia é o relatório).</summary>
internal sealed record DiagnosticsDto(IReadOnlyList<DiagnosticItemDto> Items, IReadOnlyList<DiagnosticFile> Files);

internal sealed record DiagnosticsFixParams(string Fix);

internal sealed record DiagnosticsFixDto(string Message);

internal sealed record DiagnosticsSavedDto(string? Path);

/// <summary>O diagnóstico com 1 clique (<c>diagnostics/*</c>): confere, conserta o que é seguro e salva o relatório.</summary>
internal sealed class DiagnosticsStudioService
{
    private readonly RuntimeService _runtime;
    private readonly AiService _ai;
    private readonly AudioStudioService _audio;
    private readonly IStudioShell _shell;
    private readonly Func<IReadOnlyList<(string Name, uint RttMs, bool Ready)>> _friends;
    private IReadOnlyList<DiagnosticFile> _files = [];

    public DiagnosticsStudioService(JsonRpcHost rpc, RuntimeService runtime, AiService ai, AudioStudioService audio, IStudioShell shell,
        Func<IReadOnlyList<(string Name, uint RttMs, bool Ready)>> friends)
    {
        _runtime = runtime;
        _ai = ai;
        _audio = audio;
        _shell = shell;
        _friends = friends;
        rpc.Handle<DiagnosticsDto>("diagnostics/run", RunAsync);
        rpc.Handle<DiagnosticsFixParams, DiagnosticsFixDto>("diagnostics/fix", (p, ct) => FixAsync(p.Fix, ct));
        rpc.Handle<DiagnosticsSavedDto>("diagnostics/save", _ => Task.FromResult(Save()));
    }

    private async Task<DiagnosticsDto> RunAsync(CancellationToken ct)
    {
        if (_ai.Enabled)
        {
            await _ai.RefreshAsync(ct);
        }

        var status = _runtime.GetStatus();
        var facts = (await DiagnosticProbe.CollectAsync(
            _runtime.BridgeState, _runtime.ControlAddress, status.BridgeMessage, _ai.Status,
            _audio.Listening.Status(AudioSource.Microphone), _audio.Voice.Status, ct)) with { Friends = _friends() };
        var items = DiagnosticChecks.Evaluate(facts);
        var version = typeof(DiagnosticsStudioService).Assembly.GetName().Version?.ToString(3) ?? "?";
        _files = await Task.Run(() => DiagnosticReport.Build(items, Logs(), version), ct);
        return new DiagnosticsDto(
            items.Select(i => new DiagnosticItemDto(i.Id, i.Group, RuntimeService.Camel(i.Level.ToString()), i.Title, i.Text, i.Fix, i.FixLabel)).ToList(), _files);
    }

    private async Task<DiagnosticsFixDto> FixAsync(string fix, CancellationToken ct)
    {
        switch (fix)
        {
            case "restartBridge":
                await _runtime.RestartBridgeAsync();
                return new DiagnosticsFixDto("Ponte reiniciada.");
            case "startMotor":
                return new DiagnosticsFixDto(_ai.StartMotor().Message);
            case var _ when fix.StartsWith("updateMod:", StringComparison.Ordinal):
                var game = fix["updateMod:".Length..];
                var status = await Task.Run(() => GameInstallers.Find(game)?.Detect(), ct);
                if (status is not { State: InstallState.Outdated, Targets.Count: 1 })
                {
                    throw new StudioException("Abra \"Jogos e mods\" para escolher onde atualizar.");
                }

                if (_runtime.Games.Any(g => g.Connected && string.Equals(g.GameId, game, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new StudioException("Feche o jogo antes de atualizar o mod.");
                }

                return new DiagnosticsFixDto((await _runtime.InstallModAsync(game, status.Targets[0].Id, ct)).Message);
            default:
                throw new StudioException("Conserto desconhecido.");
        }
    }

    /// <summary>Salva exatamente o que a prévia mostrou.</summary>
    private DiagnosticsSavedDto Save()
    {
        if (_files.Count == 0)
        {
            throw new StudioException("Rode o diagnóstico antes de salvar.");
        }

        var path = _shell.SaveFile("Salvar o relatório", $"modbridge-diagnostico-{DateTime.Now:yyyyMMdd-HHmm}.zip", "Relatório (*.zip)|*.zip");
        if (path is null)
        {
            return new DiagnosticsSavedDto(null);
        }

        try
        {
            DiagnosticReport.Save(path, _files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException("Não foi possível salvar o relatório: " + ex.Message);
        }

        _shell.RevealInExplorer(path);
        return new DiagnosticsSavedDto(path);
    }

    /// <summary>O log do MCP não entra: guarda pedidos feitos em conversa.</summary>
    private static IEnumerable<(string Name, string Path)> Logs()
    {
        yield return ("bridge.log", BridgeLogFile.DefaultPath);
        yield return ("bridge.anterior.log", BridgeLogFile.DefaultPath + ".1");
        yield return ("studio.log", StudioDiagnostics.LogPath);
        var games = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games");
        yield return ("skyrim-plugin.log", Path.Combine(games, "Skyrim Special Edition", "SKSE", "ModBridge.log"));
        yield return ("skyrim-link.log", Path.Combine(games, "Skyrim Special Edition", "SKSE", "ModBridge.shim.log"));
        if (GameInstallers.Find(CyberpunkInstaller.Id) is CyberpunkInstaller cyberpunk)
        {
            if (cyberpunk.LastProxyLog() is { } proxy)
            {
                yield return ("cyberpunk-proxy.log", proxy);
            }

            yield return ("cyberpunk.log", cyberpunk.GameLogFile);
        }

        if (GameInstallers.Find(DarkSouls3Installer.Id) is DarkSouls3Installer souls)
        {
            if (souls.LastProxyLog() is { } proxy)
            {
                yield return ("darksouls3-proxy.log", proxy);
            }

            yield return ("darksouls3.log", souls.GameLogFile);
        }
    }
}
