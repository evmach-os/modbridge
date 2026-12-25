using System.Diagnostics;

namespace ModBridge.Scripting;

/// <summary>
/// Confere se <c>AssemblyLoadContext</c>s coletáveis foram mesmo descarregados (via <see cref="WeakReference"/>
/// + GC). Usado nos testes de vazamento do hot reload.
/// </summary>
public static class UnloadVerifier
{
    /// <summary>Quantas referências ainda estão vivas (sem forçar GC).</summary>
    public static int CountAlive(IEnumerable<WeakReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        return references.Count(r => r.IsAlive);
    }

    /// <summary>
    /// Força coletas até todas as referências morrerem ou o tempo acabar. Devolve quantas continuam vivas
    /// (0 = tudo descarregado).
    /// </summary>
    public static async Task<int> WaitForUnloadAsync(
        IReadOnlyCollection<WeakReference> references,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(references);
        var limit = timeout ?? TimeSpan.FromSeconds(15);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            Collect();
            var alive = CountAlive(references);
            if (alive == 0 || Stopwatch.GetElapsedTime(start) >= limit)
            {
                return alive;
            }

            // Dá tempo para timers/continuações pendentes soltarem as últimas referências.
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Versão síncrona de <see cref="WaitForUnloadAsync"/> (até <paramref name="maxIterations"/> coletas).</summary>
    public static bool WaitForUnload(IReadOnlyCollection<WeakReference> references, int maxIterations = 20)
    {
        ArgumentNullException.ThrowIfNull(references);
        for (var i = 0; i < maxIterations; i++)
        {
            Collect();
            if (CountAlive(references) == 0)
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return CountAlive(references) == 0;
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
