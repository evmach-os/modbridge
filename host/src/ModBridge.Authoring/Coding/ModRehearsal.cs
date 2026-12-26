using System.Collections.Concurrent;
using System.Text;
using ModBridge.Authoring.Agents;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Authoring.Coding;

/// <summary>O que aconteceu ao rodar o mod (no ensaio ou no jogo).</summary>
/// <param name="Ok">Compilou e nenhum script deu erro. Não quer dizer que fez o que o usuário queria: isso só ele responde.</param>
/// <param name="Compiled">Compilou e carregou.</param>
/// <param name="Errors">Erros, sem repetição.</param>
/// <param name="Events">Quantos eventos de cada tipo o jogo mandou.</param>
/// <param name="Log">As últimas linhas do mod.</param>
/// <param name="Tests">O que o ensaio fez.</param>
public sealed record ModRunReport(
    bool Ok,
    bool Compiled,
    IReadOnlyList<string> Errors,
    IReadOnlyDictionary<string, int> Events,
    IReadOnlyList<string> Log,
    IReadOnlyList<string> Tests)
{
    /// <summary>O relato para a IA corrigir.</summary>
    public string ForModel()
    {
        var text = new StringBuilder();
        if (Tests.Count > 0)
        {
            text.Append("O que foi testado: ").AppendJoin("; ", Tests).AppendLine(".");
        }

        text.AppendLine(Errors.Count == 0 ? "Nenhum erro de script." : "Erros:");
        foreach (var error in Errors)
        {
            text.Append("- ").AppendLine(error);
        }

        if (Events.Count > 0)
        {
            text.Append("Eventos do jogo: ").AppendJoin(", ", Events.Select(e => $"{e.Key} x{e.Value}")).AppendLine(".");
        }

        if (Log.Count > 0)
        {
            text.AppendLine("Fim do log do mod:").AppendJoin('\n', Log);
        }

        return text.ToString().TrimEnd();
    }
}

/// <summary>
/// O ensaio: roda o projeto por alguns segundos num jogo simulado próprio (<see cref="MockGame"/>), com o estado numa pasta
/// temporária, e faz os testes do cartão. Não toca no save nem no estado do projeto. O código roda de verdade no computador: o
/// aviso de segurança vem antes, igual ao "Rodar".
/// </summary>
public static class ModRehearsal
{
    private const int MaxErrors = 12;
    private const int MaxLog = 60;

    private static readonly TimeSpan s_settle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_perTest = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan s_finish = TimeSpan.FromSeconds(6);

    /// <summary>O ensaio sabe fazer este teste?</summary>
    public static bool Accepts(ModTest test) => test.Kind switch
    {
        "chat" => test.Value.Length > 0,
        "hora" => test.Value.ToLowerInvariant() is "dia" or "noite",
        "clima" => test.Value.ToLowerInvariant() is WeatherKinds.Clear or WeatherKinds.Rain or WeatherKinds.Thunder,
        _ => false,
    };

    /// <summary>Roda o ensaio.</summary>
    /// <param name="projectDirectory">A pasta do projeto (o que está no disco).</param>
    /// <param name="tests">Os testes do cartão.</param>
    /// <param name="bridgeExecutable">O bridge (nulo = o do app).</param>
    /// <param name="report">Recebe cada passo.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="AuthoringException">O jogo simulado não subiu.</exception>
    public static async Task<ModRunReport> RunAsync(
        string projectDirectory, IReadOnlyList<ModTest> tests, string? bridgeExecutable, Action<AgentStep> report, CancellationToken ct)
    {
        report(new AgentStep("status", "Abrindo o jogo simulado."));
        MockGame game;
        try
        {
            game = await MockGame.StartAsync("ensaio", bridgeExecutable, ct).ConfigureAwait(false);
        }
        catch (MockGameException ex)
        {
            throw new AuthoringException(ex.Message + (ex.BridgeLog.Count == 0 ? string.Empty : "\n" + string.Join('\n', ex.BridgeLog)), ex);
        }
        catch (Exception ex) when (ex is ModBridgeException or TimeoutException)
        {
            throw new AuthoringException($"O jogo simulado não respondeu: {ex.Message}", ex);
        }

        await using (game.ConfigureAwait(false))
        {
            var recorder = new ModRunRecorder();
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var host = new ProjectHost(game.Client, game.Session, new ProjectHostOptions
            {
                ProjectDirectory = projectDirectory,
                WatchForChanges = false,
                PersistState = false,
                StateDirectory = game.StateDirectory,
                Log = recorder,
            });
            host.ScriptError += (_, e) => recorder.AddError(e);
            host.EventReceived += (_, e) => recorder.AddEvent(e.Type);
            var loops = new List<Task>();
            var done = new List<string>();
            try
            {
                var build = await host.StartAsync(ct).ConfigureAwait(false);
                if (!build.Success)
                {
                    foreach (var diagnostic in build.Diagnostics.Where(d => d.Severity == ScriptDiagnosticSeverity.Error))
                    {
                        recorder.AddError(diagnostic.ToString());
                    }

                    return recorder.ToReport(compiled: false, done);
                }

                var tick = TimeSpan.FromMilliseconds(Math.Clamp(host.Project.Manifest.TickMs, 1, 10_000));
                loops.Add(Task.Run(() => host.RunTickLoopAsync(tick, 0, stopping.Token), CancellationToken.None));
                loops.Add(Task.Run(() => host.PumpEventsAsync(stopping.Token), CancellationToken.None));
                await Task.Delay(s_settle, ct).ConfigureAwait(false);
                foreach (var test in tests.Where(Accepts))
                {
                    var name = Describe(test);
                    report(new AgentStep("status", "Ensaio: " + name + "."));
                    done.Add(await ActAsync(game.Session, test, ct).ConfigureAwait(false) is { } failure ? $"{name} (não deu: {failure})" : name);
                    await Task.Delay(s_perTest, ct).ConfigureAwait(false);
                }

                await Task.Delay(s_finish, ct).ConfigureAwait(false);
                foreach (var loop in loops.Where(l => l.IsFaulted))
                {
                    recorder.AddError("o laço do projeto parou: " + loop.Exception!.GetBaseException().Message);
                }
            }
            finally
            {
                await stopping.CancelAsync().ConfigureAwait(false);
                await QuietlyAsync(Task.WhenAll(loops), 5).ConfigureAwait(false);
                await QuietlyAsync(host.DisposeAsync().AsTask(), 15).ConfigureAwait(false); // OnStop também pode dar erro: entra no relato
            }

            return recorder.ToReport(compiled: true, done);
        }
    }

    private static string Describe(ModTest test) => test.Kind switch
    {
        "chat" => $"o jogador escreve \"{test.Value}\"",
        "hora" => test.Value.Equals("noite", StringComparison.OrdinalIgnoreCase) ? "anoitece" : "amanhece",
        _ => $"o clima vira {test.Value}",
    };

    private static async Task<string?> ActAsync(GameSession session, ModTest test, CancellationToken ct)
    {
        try
        {
            switch (test.Kind)
            {
                case "chat":
                    await session.Player.ChatAsync(test.Value, ct: ct).ConfigureAwait(false);
                    break;
                case "hora":
                    var world = await session.World.GetAsync(ct: ct).ConfigureAwait(false);
                    var day = world.DayLengthMs > 0 ? world.DayLengthMs : 1_200_000;
                    // 0 = nascer do sol: um quarto do dia é meio-dia, três quartos é meia-noite.
                    await session.World.SetTimeAsync(test.Value.Equals("noite", StringComparison.OrdinalIgnoreCase) ? day * 3 / 4 : day / 4, ct: ct).ConfigureAwait(false);
                    break;
                default:
                    await session.World.SetWeatherAsync(test.Value.ToLowerInvariant(), ct: ct).ConfigureAwait(false);
                    break;
            }

            return null;
        }
        catch (ModBridgeException ex)
        {
            return ex.Message;
        }
    }

    private static async Task QuietlyAsync(Task task, int seconds)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    /// <summary>Um erro de script numa linha, com o arquivo quando a pilha tem.</summary>
    public static string Describe(ScriptErrorEventArgs e)
    {
        var place = e.Details.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains(".cs:", StringComparison.OrdinalIgnoreCase) || l.Contains(".lua:", StringComparison.OrdinalIgnoreCase) || l.Contains(".ts:", StringComparison.OrdinalIgnoreCase));
        return $"{e.Script}, em {e.Phase}: {e.ExceptionType}: {e.Message}" + (place is null ? string.Empty : $" ({MotorConversation.Trim(place, 300)})");
    }

    /// <summary>Junta erros, eventos e log de uma execução (de qualquer thread).</summary>
    private sealed class ModRunRecorder : IScriptLog
    {
        private readonly ConcurrentQueue<string> _errors = new();
        private readonly ConcurrentQueue<string> _log = new();
        private readonly ConcurrentDictionary<string, int> _events = new(StringComparer.Ordinal);

        public void AddError(ScriptErrorEventArgs e) => AddError(Describe(e));

        public void AddError(string text)
        {
            if (_errors.Count < MaxErrors && !_errors.Contains(text))
            {
                _errors.Enqueue(text);
            }
        }

        public void AddEvent(string type) => _events.AddOrUpdate(type, 1, (_, n) => n + 1);

        public void Write(ScriptLogLevel level, string message)
        {
            if (level == ScriptLogLevel.Debug)
            {
                return;
            }

            _log.Enqueue((level switch { ScriptLogLevel.Error => "ERRO ", ScriptLogLevel.Warning => "AVISO ", _ => string.Empty }) + MotorConversation.Trim(message, 400));
            while (_log.Count > MaxLog && _log.TryDequeue(out _))
            {
            }
        }

        public IScriptLog ForCategory(string category) => this;

        public ModRunReport ToReport(bool compiled, IReadOnlyList<string> tests) => new(
            compiled && _errors.IsEmpty, compiled, [.. _errors], new SortedDictionary<string, int>(_events.ToDictionary(e => e.Key, e => e.Value)), [.. _log], tests);
    }
}
