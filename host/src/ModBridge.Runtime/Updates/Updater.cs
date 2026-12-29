using System.Diagnostics;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// Vê se há versão nova, baixa, confere e troca. Não sabe de telas nem do que está aberto: quem chama decide a hora.
/// </summary>
public sealed class Updater(ReleaseSource source, ProgramFolder folder, UpdateStore store, ReleaseVersion running, TimeProvider? clock = null) : IDisposable
{
    /// <summary>Confere sozinho no máximo uma vez neste tempo.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);

    /// <summary>Sem internet, tenta de novo depois disto.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromHours(1);

    /// <summary>O comando que só confere se este programa abre neste computador: grava a versão no arquivo e sai.</summary>
    public const string ProbeCommand = "conferir-versao";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public ProgramFolder Folder => folder;

    public UpdateStore Store => store;

    public ReleaseVersion Running => running;

    /// <summary>A versão mais nova que esta que a pessoa quer conhecer, das que já se sabe; nulo = em dia.</summary>
    public KnownRelease? Newer => Newest(store.State.Releases, running, store.State.Options.Betas);

    /// <summary>Avisar dela agora?</summary>
    public bool ShouldTell => Newer is { } found && found.Version != store.State.Ignored && _clock.GetUtcNow() >= store.State.LaterUntil;

    internal static KnownRelease? Newest(IEnumerable<KnownRelease> releases, ReleaseVersion running, bool betas) =>
        releases.Select(r => (Release: r, Version: ReleaseVersion.TryParse(r.Version)))
            .Where(r => r.Version is not null && r.Version.CompareTo(running) > 0 && (!r.Version.IsBeta || betas || running.IsBeta))
            .OrderByDescending(r => r.Version).Select(r => r.Release).FirstOrDefault();

    /// <summary>O que mudou entre esta versão e <paramref name="to"/>, da mais nova para a mais antiga.</summary>
    public IReadOnlyList<KnownRelease> Changes(ReleaseVersion to) =>
        [.. store.State.Releases.Where(r => ReleaseVersion.TryParse(r.Version) is { } v && v.CompareTo(running) > 0 && v.CompareTo(to) <= 0 && (!v.IsBeta || to.IsBeta))];

    /// <summary>Está na hora de conferir sozinho?</summary>
    public bool IsDue => store.State.Options.Check && _clock.GetUtcNow() >= store.State.NextCheck;

    /// <summary>Lê a lista de versões. Se falhar, marca a próxima tentativa e lança <see cref="UpdateException"/>.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            var releases = await source.ListAsync(ct).ConfigureAwait(false);
            var now = _clock.GetUtcNow();
            store.Change(s => s with
            {
                CheckedAt = now, NextCheck = now + Every, Releases = [.. releases.Select(r => new KnownRelease(r.Version.ToString(), r.At, r.Notes, r.Size))],
            });
        }
        catch (UpdateException ex)
        {
            var next = _clock.GetUtcNow() + Retry;
            store.Change(s => s with { NextCheck = ex.RetryAt is { } at && at > next ? (at < next + Every ? at : next + Every) : next });
            throw;
        }
    }

    /// <summary>Uma versão publicada, pelo número; nulo = não existe.</summary>
    public Task<Release?> FindAsync(ReleaseVersion version, CancellationToken ct) => source.FindAsync(version, ct);

    /// <summary>Deixa uma versão pronta em <see cref="ProgramFolder.Next"/>: baixa, confere e vê se ela abre neste computador.</summary>
    public async Task PrepareAsync(ReleaseVersion version, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        if (folder.WhyNot() is { } why)
        {
            throw new UpdateException(why);
        }

        if (folder.NextVersion == version && PackageList.Read(folder.Next)!.FirstWrong(folder.Next) is null)
        {
            return;
        }

        var release = await source.FindAsync(version, ct).ConfigureAwait(false) ?? throw new UpdateException($"A versão {version} não está entre as publicadas.");
        await source.FetchAsync(release, folder.Next, progress is null ? null : new Bytes(progress, release.Size), ct).ConfigureAwait(false);
        try
        {
            await ProbeAsync(version, ct).ConfigureAwait(false);
        }
        catch
        {
            ReleaseSource.Remove(folder.Next);
            throw;
        }
    }

    /// <summary>
    /// Abre a versão que acabou de entrar e espera ela dizer que abriu (<see cref="Opened"/>). Se ela fechar antes disso, a anterior volta e é aberta.
    /// </summary>
    public async Task ReopenAsync(IReadOnlyList<string> arguments, TimeSpan patience)
    {
        await File.WriteAllTextAsync(folder.Waiting, running.ToString()).ConfigureAwait(false);
        using (var next = Start(arguments))
        {
            var failed = false;
            var limit = Stopwatch.StartNew();
            while (File.Exists(folder.Waiting) && limit.Elapsed < patience)
            {
                if (next.HasExited)
                {
                    var to = PackageList.Read(Path.GetDirectoryName(folder.Program)!)?.Version.ToString() ?? "nova";
                    File.Delete(folder.Waiting);
                    folder.TakePrevious();
                    folder.Swap();
                    store.Change(s => s with { Ignored = to, OfferMods = false, Outcome = new(running.ToString(), to, $"A versão {to} não abriu neste computador, e a {running} voltou.") });
                    failed = true;
                    break;
                }

                await Task.Delay(200).ConfigureAwait(false);
            }

            if (!failed)
            {
                return;
            }
        }

        using var _ = Start([.. arguments.Where(a => a.StartsWith("--", StringComparison.Ordinal))]); // sem o convite
    }

    /// <summary>Esta versão abriu: quem a pôs no lugar pode ir embora.</summary>
    public void Opened()
    {
        try
        {
            File.Delete(folder.Waiting);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // sem a pasta, ninguém espera
        }
    }

    /// <summary>
    /// Guarda onde o .NET extraiu esta versão e apaga o que sobrou das que não são esta nem a anterior (uns 250 MB cada). A que estiver em uso fica.
    /// </summary>
    /// <param name="extracted">A pasta de extração em uso.</param>
    public void TidyExtracted(string extracted)
    {
        var mine = Path.TrimEndingDirectorySeparator(Path.GetFullPath(extracted));
        var known = store.State.Extracted;
        if (known.FirstOrDefault() == mine)
        {
            return;
        }

        store.Change(s => s with { Extracted = [mine, .. known.Where(k => k != mine).Take(1)] });
        foreach (var old in known.Where(k => k != mine).Skip(1).Where(k => Path.GetDirectoryName(k) == Path.GetDirectoryName(mine) && Directory.Exists(k)))
        {
            try
            {
                var gone = old + ".velha";
                Directory.Move(old, gone); // recusa se algo dali estiver aberto
                Directory.Delete(gone, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // em uso, por exemplo, por uma ferramenta de IA ligada ao ModBridge
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => source.Dispose();

    private Process Start(IReadOnlyList<string> arguments) =>
        Process.Start(new ProcessStartInfo(folder.Program, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(folder.Program)! })
        ?? throw new InvalidOperationException("o Windows não abriu o programa");

    // Antes de trocar: um antivírus que bloqueia ou um Windows sem suporte aparecem aqui, com a versão atual intacta.
    private async Task ProbeAsync(ReleaseVersion version, CancellationToken ct)
    {
        var answer = folder.Next + ".txt";
        File.Delete(answer);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3)); // a primeira abertura extrai tudo
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(folder.Next, PackageList.Program), [ProbeCommand, answer]) { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            if (!File.Exists(answer) || ReleaseVersion.TryParse(await File.ReadAllTextAsync(answer, ct).ConfigureAwait(false)) != version)
            {
                throw new UpdateException($"A versão {version} não abriu neste computador e não foi instalada. O antivírus pode ter bloqueado.");
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new UpdateException($"O Windows não deixou abrir a versão {version}: {ex.Message}", ex);
        }
        finally
        {
            File.Delete(answer);
        }
    }

    private sealed class Bytes(IProgress<(long, long)> progress, long total) : IProgress<long>
    {
        public void Report(long value) => progress.Report((value, total));
    }
}
