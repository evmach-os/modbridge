using System.IO;
using ModBridge.Memory;
using ModBridge.Scripting;

namespace ModBridge.Studio.Services;

/// <summary>
/// A memória de um projeto aberta para a aba Memória: o <see cref="MemoryStore"/> do <c>ProjectHost</c> em execução
/// (<see cref="Live"/>; nunca descartado aqui) ou um store temporário na pasta do projeto, descartado no fim (grava antes).
/// <see cref="Store"/> nulo = sem projeto ou nada gravado ainda (nada é criado no disco só para olhar).
/// </summary>
internal sealed class MemoryAccess : IAsyncDisposable
{
    private bool _disposed;

    private MemoryAccess(MemoryStore? store, bool live, string? projectDirectory, MemoryStorage storage, string? location, string? warning)
    {
        Store = store;
        Live = live;
        ProjectDirectory = projectDirectory;
        Storage = storage;
        Location = location;
        Warning = warning;
    }

    /// <summary>O store (nulo = nada para ler).</summary>
    public MemoryStore? Store { get; }

    /// <summary>O store é o do projeto em execução (ao vivo).</summary>
    public bool Live { get; }

    /// <summary>Pasta do projeto (nula = nenhum projeto aberto).</summary>
    public string? ProjectDirectory { get; }

    /// <summary>Formato da memória (do store em execução ou do manifesto).</summary>
    public MemoryStorage Storage { get; }

    /// <summary>Onde a memória fica, relativo ao projeto (<c>.state/memoria</c> ou <c>.state/memoria.db</c>); nulo sem projeto.</summary>
    public string? Location { get; }

    /// <summary>Aviso ao ler o manifesto (vale o padrão: JSON), se houver.</summary>
    public string? Warning { get; }

    /// <summary><c>none</c> (sem projeto) | <c>running</c> (ao vivo) | <c>disk</c> (projeto parado).</summary>
    public string Source => ProjectDirectory is null ? "none" : Live ? "running" : "disk";

    /// <summary>Sem projeto aberto: nada para ler.</summary>
    public static MemoryAccess None() => new(null, live: false, projectDirectory: null, MemoryStorage.Json, location: null, warning: null);

    /// <summary>O store do projeto em execução (não é descartado no fim).</summary>
    public static MemoryAccess ForLive(MemoryStore store, string projectDirectory)
    {
        var full = Path.GetFullPath(projectDirectory);
        return new MemoryAccess(store, live: true, full, store.Options.Storage, MemoryBrowser.RelativeLocation(full, store.Options), warning: null);
    }

    /// <summary>
    /// Store temporário na pasta do projeto, no formato do manifesto (<see cref="ScriptProject.CreateMemoryOptions"/>).
    /// Sem nada gravado ainda (pasta <c>.state/memoria</c> ou arquivo <c>.state/memoria.db</c> ausentes):
    /// <see cref="Store"/> nulo.
    /// </summary>
    public static MemoryAccess OpenTemporary(string projectDirectory)
    {
        var full = Path.GetFullPath(projectDirectory);
        var (options, warning) = MemoryBrowser.ProjectOptions(full);
        var store = MemoryBrowser.HasData(options) ? new MemoryStore(options) : null;
        return new MemoryAccess(store, live: false, full, options.Storage, MemoryBrowser.RelativeLocation(full, options), warning);
    }

    /// <summary>Temporário: grava o que mudou e descarta. Ao vivo: nada (o host cuida).</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Live || Store is null)
        {
            return;
        }

        try
        {
            await Store.FlushAsync(CancellationToken.None);
        }
        finally
        {
            await Store.DisposeAsync();
        }
    }
}

/// <summary>
/// Operações da aba Memória sobre um <see cref="MemoryStore"/>: listar, ler, apagar um fato, um episódio ou uma relação,
/// limpar. Sem dependência do WPF (os testes do Studio compilam este arquivo).
/// </summary>
internal static class MemoryBrowser
{
    // ------------------------------------------------------------------ manifesto e lugar no disco

    /// <summary>
    /// Opções do store do projeto, no formato da seção <c>"memory"</c> do manifesto — as mesmas do <c>ProjectHost</c>
    /// (<see cref="ScriptProject.CreateMemoryOptions"/>, sem resumo por IA: o Studio só lê e apaga). Manifesto ilegível ou
    /// seção inválida: o padrão (JSON em <c>.state/memoria</c>) e um aviso.
    /// </summary>
    public static (MemoryOptions Options, string? Warning) ProjectOptions(string projectDirectory)
    {
        var full = Path.GetFullPath(projectDirectory);
        try
        {
            return (ScriptProject.Load(full).CreateMemoryOptions(), null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            var directory = Path.Combine(full, ".state", MemoryOptions.DefaultFolderName);
            return (
                ProjectMemorySettings.Default.ToOptions(directory),
                $"Não foi possível ler o {ScriptProject.ManifestFileName}: {ex.Message} Mostrando a memória no formato padrão (JSON em .state/{MemoryOptions.DefaultFolderName}).");
        }
    }

    /// <summary>Já há memória gravada (a pasta, no JSON; o <c>memoria.db</c>, no SQLite)?</summary>
    public static bool HasData(MemoryOptions options)
    {
        try
        {
            return options.Storage == MemoryStorage.Sqlite
                ? File.Exists(options.DatabasePath)
                : Directory.Exists(options.Directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Onde a memória fica, relativo ao projeto e com <c>/</c> (<c>.state/memoria</c> ou <c>.state/memoria.db</c>).</summary>
    public static string RelativeLocation(string projectDirectory, MemoryOptions options)
    {
        var path = options.Storage == MemoryStorage.Sqlite ? options.DatabasePath : Path.GetFullPath(options.Directory);
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(projectDirectory), path);
            return (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative)
                .Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    // ------------------------------------------------------------------ operações

    /// <summary>Memórias do store (inclui as do disco ainda não abertas): por mundo (as globais por último), depois nome.</summary>
    public static async Task<IReadOnlyList<MemoryInfo>> ListAsync(MemoryStore? store, CancellationToken ct)
    {
        if (store is null)
        {
            return [];
        }

        var list = await store.ListAsync(ct);
        return list
            .OrderBy(m => m.IsGlobal)
            .ThenBy(m => m.World, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A memória inteira de um personagem; nula se não existe (nada é criado).</summary>
    public static Task<MemorySnapshot?> GetAsync(MemoryStore? store, string world, string name, CancellationToken ct)
    {
        if (store is null || string.IsNullOrWhiteSpace(world) || string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult<MemorySnapshot?>(null);
        }

        return store.GetSnapshotAsync(world, name, ct);
    }

    /// <summary>Apaga um fato e grava. Falso = a memória ou o fato não existem.</summary>
    public static async Task<bool> DeleteFactAsync(MemoryStore? store, string world, string name, string key, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        var memory = await OpenExistingAsync(store, world, name, ct);
        if (memory is null || !memory.RemoveFact(key))
        {
            return false;
        }

        await memory.SaveAsync(ct);
        return true;
    }

    /// <summary>Apaga um episódio (pelo id) e grava. Falso = a memória ou o episódio não existem.</summary>
    public static async Task<bool> DeleteEpisodeAsync(MemoryStore? store, string world, string name, long id, CancellationToken ct)
    {
        var memory = await OpenExistingAsync(store, world, name, ct);
        if (memory is null || !memory.Forget(id))
        {
            return false;
        }

        await memory.SaveAsync(ct);
        return true;
    }

    /// <summary>Apaga a relação com <paramref name="who"/> e grava. Falso = a memória ou a relação não existem.</summary>
    public static async Task<bool> DeleteRelationshipAsync(MemoryStore? store, string world, string name, string who, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(who))
        {
            return false;
        }

        var memory = await OpenExistingAsync(store, world, name, ct);
        if (memory is null || !memory.ForgetRelationship(who))
        {
            return false;
        }

        await memory.SaveAsync(ct);
        return true;
    }

    /// <summary>
    /// Limpa a memória de um personagem (<see cref="MemoryStore.DeleteAsync"/>): apaga do disco e, se estiver aberta
    /// (projeto rodando), esvazia a mesma instância que os scripts seguram — eles continuam usando, do zero. Some da lista
    /// até ganhar algo novo. Falso = não existia.
    /// </summary>
    public static async Task<bool> ClearAsync(MemoryStore? store, string world, string name, CancellationToken ct)
    {
        var snapshot = await GetAsync(store, world, name, ct);
        if (store is null || snapshot is null)
        {
            return false;
        }

        return await store.DeleteAsync(snapshot.World, snapshot.Name, ct);
    }

    /// <summary>A memória (mesma instância do store), só se já existir: <see cref="MemoryStore.Get"/> criaria uma nova.</summary>
    private static async Task<CharacterMemory?> OpenExistingAsync(MemoryStore? store, string world, string name, CancellationToken ct)
    {
        var snapshot = await GetAsync(store, world, name, ct);
        return store is null || snapshot is null ? null : store.Get(snapshot.Name, snapshot.World);
    }
}
