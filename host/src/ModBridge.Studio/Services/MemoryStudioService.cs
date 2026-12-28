using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Aba "Memória" do painel IA (<c>memory/*</c>): a memória dos personagens do projeto aberto (<c>ctx.Memory</c>).
/// Projeto aberto rodando no Studio (F5 ou segundo plano, mesmo processo) → o <see cref="MemoryStore"/> do
/// <see cref="ProjectHost"/> dele (ao vivo; apagar mexe nas mesmas instâncias dos scripts); parado → um store temporário
/// na pasta do projeto, no formato do manifesto (<see cref="MemoryAccess.OpenTemporary"/>), descartado depois; sem projeto
/// → lista vazia. As operações passam uma de cada vez (dois stores temporários nunca escrevem juntos).
/// </summary>
internal sealed class MemoryStudioService
{
    private readonly ProjectService _projects;
    private readonly RunService _run;
    private readonly RuntimeService _runtime;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MemoryStudioService(ProjectService projects, RunService run, RuntimeService runtime)
    {
        _projects = projects;
        _run = run;
        _runtime = runtime;
    }

    /// <summary><c>memory/list</c>.</summary>
    public Task<MemoryListDto> ListAsync(CancellationToken ct) =>
        RunAsync<MemoryListDto>(ListCoreAsync, ct);

    /// <summary><c>memory/get</c>: a memória inteira (nula se não existe).</summary>
    public Task<MemorySnapshotDto?> GetAsync(MemoryKeyParams p, CancellationToken ct)
    {
        var (world, name) = Key(p.World, p.Name);
        return RunAsync<MemorySnapshotDto?>((access, token) => SnapshotAsync(access, world, name, token), ct);
    }

    /// <summary><c>memory/deleteFact</c>: devolve a memória atualizada (nula se não existe mais).</summary>
    public Task<MemorySnapshotDto?> DeleteFactAsync(MemoryFactParams p, CancellationToken ct)
    {
        var (world, name) = Key(p.World, p.Name);
        var key = Required(p.Key, "Informe a chave do fato.");
        return RunAsync<MemorySnapshotDto?>(async (access, token) =>
        {
            await MemoryBrowser.DeleteFactAsync(access.Store, world, name, key, token);
            return await SnapshotAsync(access, world, name, token);
        }, ct);
    }

    /// <summary><c>memory/deleteEpisode</c>: devolve a memória atualizada (nula se não existe mais).</summary>
    public Task<MemorySnapshotDto?> DeleteEpisodeAsync(MemoryEpisodeParams p, CancellationToken ct)
    {
        var (world, name) = Key(p.World, p.Name);
        return RunAsync<MemorySnapshotDto?>(async (access, token) =>
        {
            await MemoryBrowser.DeleteEpisodeAsync(access.Store, world, name, p.Id, token);
            return await SnapshotAsync(access, world, name, token);
        }, ct);
    }

    /// <summary><c>memory/deleteRelationship</c>: devolve a memória atualizada (nula se não existe mais).</summary>
    public Task<MemorySnapshotDto?> DeleteRelationshipAsync(MemoryRelationshipParams p, CancellationToken ct)
    {
        var (world, name) = Key(p.World, p.Name);
        var who = Required(p.Who, "Informe com quem é a relação.");
        return RunAsync<MemorySnapshotDto?>(async (access, token) =>
        {
            await MemoryBrowser.DeleteRelationshipAsync(access.Store, world, name, who, token);
            return await SnapshotAsync(access, world, name, token);
        }, ct);
    }

    /// <summary>
    /// <c>memory/clear</c>: apaga a memória do personagem (do disco e, ao vivo, esvazia a instância que os scripts usam).
    /// Devolve a lista atualizada.
    /// </summary>
    public Task<MemoryListDto> ClearAsync(MemoryKeyParams p, CancellationToken ct)
    {
        var (world, name) = Key(p.World, p.Name);
        return RunAsync<MemoryListDto>(async (access, token) =>
        {
            // Dá para desfazer: a situação de agora fica guardada antes.
            if (_projects.Current is { } project)
            {
                await (access.Store?.FlushAsync(token) ?? Task.CompletedTask);
                ProjectStateArchive.Keep(project, "Antes de apagar");
            }

            await MemoryBrowser.ClearAsync(access.Store, world, name, token);
            return await ListCoreAsync(access, token);
        }, ct);
    }

    /// <summary>
    /// Guarda a aparência escolhida no Studio onde os projetos do parceiro a leem (memória global "Parceiro", fato
    /// "aparencia"): no projeto aberto e no que roda em segundo plano. Sem memória no disco e sem projeto rodando, não cria nada.
    /// </summary>
    public async Task RememberAppearanceAsync(string avatar, CancellationToken ct)
    {
        async Task<bool> Set(MemoryStore? store, CancellationToken token)
        {
            if (store is null)
            {
                return false;
            }

            var memory = store.Get("Parceiro", MemoryStore.GlobalWorld);
            memory.SetFact("aparencia", avatar);
            await memory.SaveAsync(token);
            return true;
        }

        await RunAsync((access, token) => Set(access.Store, token), ct);
        if (_runtime.AgentHost?.Memory is { } background)
        {
            try
            {
                await Set(background, ct);
            }
            catch (ObjectDisposedException)
            {
                // Parou agora: não há script para pôr a skin de volta.
            }
        }
    }

    // ------------------------------------------------------------------ acesso

    /// <summary>
    /// Roda <paramref name="work"/> fora da thread da UI com a memória do projeto aberto. Se o projeto parar no meio (o
    /// store do host é descartado), tenta de novo pelo disco.
    /// </summary>
    private async Task<T> RunAsync<T>(Func<MemoryAccess, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                var directory = _projects.Current?.Directory;
                if (directory is null)
                {
                    await using var none = MemoryAccess.None();
                    return await work(none, ct);
                }

                var live = LiveStore(directory);
                if (live is not null)
                {
                    try
                    {
                        await using var running = MemoryAccess.ForLive(live, directory);
                        return await work(running, ct);
                    }
                    catch (ObjectDisposedException)
                    {
                        // O projeto parou durante a operação: o host já gravou e descartou o store; segue pelo disco.
                    }
                }

                await using var temporary = MemoryAccess.OpenTemporary(directory);
                return await work(temporary, ct);
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>O store do projeto aberto, se ele estiver rodando neste processo (F5 primeiro; depois o segundo plano).</summary>
    private MemoryStore? LiveStore(string directory)
    {
        foreach (var host in new[] { _run.Host, _runtime.AgentHost })
        {
            if (host is not null && PathUtil.SamePath(host.Project.Directory, directory) && host.Memory is { } store)
            {
                return store;
            }
        }

        return null;
    }

    private static async Task<MemoryListDto> ListCoreAsync(MemoryAccess access, CancellationToken ct)
    {
        var list = await MemoryBrowser.ListAsync(access.Store, ct);
        return new MemoryListDto(
            access.ProjectDirectory,
            access.Source,
            access.ProjectDirectory is null ? null : StorageName(access.Storage),
            access.Location,
            list.Select(ToDto).ToList(),
            access.Warning);
    }

    private static async Task<MemorySnapshotDto?> SnapshotAsync(MemoryAccess access, string world, string name, CancellationToken ct)
    {
        var snapshot = await MemoryBrowser.GetAsync(access.Store, world, name, ct);
        return snapshot is null ? null : ToDto(snapshot, access.Source);
    }

    // ------------------------------------------------------------------ conversão

    private static MemoryInfoDto ToDto(MemoryInfo m) => new(
        WorldOf(m.World, m.IsGlobal),
        m.Name,
        m.IsGlobal,
        m.Facts,
        m.Episodes,
        m.Relationships,
        m.HasSummary,
        m.UpdatedAt?.ToUnixTimeMilliseconds());

    private static MemorySnapshotDto ToDto(MemorySnapshot s, string source) => new(
        WorldOf(s.World, s.IsGlobal),
        s.Name,
        s.IsGlobal,
        string.IsNullOrWhiteSpace(s.Summary) ? null : s.Summary,
        (s.Facts ?? new Dictionary<string, JsonElement>())
            .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .Select(f => new MemoryFactDto(f.Key, CloneValue(f.Value)))
            .ToList(),
        (s.Episodes ?? [])
            .OrderByDescending(e => e.Time)
            .ThenByDescending(e => e.Id)
            .Select(e => new MemoryEpisodeDto(
                e.Id,
                e.Time.ToUnixTimeMilliseconds(),
                e.Text ?? string.Empty,
                string.IsNullOrWhiteSpace(e.Kind) ? null : e.Kind,
                (e.About ?? []).ToList(),
                e.Importance,
                string.IsNullOrWhiteSpace(e.Source) ? null : e.Source,
                e.GameDay))
            .ToList(),
        (s.Relationships ?? [])
            .OrderByDescending(r => r.Affinity)
            .ThenBy(r => r.Who, StringComparer.OrdinalIgnoreCase)
            .Select(r => new MemoryRelationshipDto(
                r.Who,
                r.Affinity,
                r.Meetings,
                r.FirstSeen?.ToUnixTimeMilliseconds(),
                r.LastSeen?.ToUnixTimeMilliseconds(),
                (r.Notes ?? []).ToList()))
            .ToList(),
        s.UpdatedAt?.ToUnixTimeMilliseconds(),
        source);

    /// <summary>Cópia independente do documento de origem (o store temporário é descartado antes de serializar).</summary>
    private static JsonElement CloneValue(JsonElement value) =>
        value.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement<object?>(null) : value.Clone();

    /// <summary>Memória global sem mundo informado → <see cref="MemoryStore.GlobalWorld"/> (é o que <c>memory/get</c> recebe de volta).</summary>
    private static string WorldOf(string? world, bool isGlobal) =>
        string.IsNullOrWhiteSpace(world) && isGlobal ? MemoryStore.GlobalWorld : world ?? string.Empty;

    private static string StorageName(MemoryStorage storage) => storage == MemoryStorage.Sqlite ? "sqlite" : "json";

    private static (string World, string Name) Key(string? world, string? name) =>
        (Required(world, "Informe o mundo da memória."), Required(name, "Informe o nome do personagem."));

    private static string Required(string? value, string message) =>
        string.IsNullOrWhiteSpace(value) ? throw new StudioException(message) : value;
}
