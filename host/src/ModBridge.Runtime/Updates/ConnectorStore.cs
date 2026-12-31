namespace ModBridge.Runtime.Updates;

/// <summary>
/// Os conectores no disco: <c>&lt;id&gt;</c> é o que vale, <c>&lt;id&gt;.anterior</c> o guardado para voltar e <c>&lt;id&gt;.nova</c> o que está
/// chegando. Trocar é só mudar nomes. Se parar no meio, <see cref="Recover"/> desfaz.
/// </summary>
/// <param name="root">A pasta de todos.</param>
public sealed class ConnectorStore(string root)
{
    private const string Coming = ".nova";
    private const string Kept = ".anterior";
    private const string Leaving = ".saindo";

    /// <summary>A pasta de todos.</summary>
    public string Root => root;

    /// <summary>Chamado antes de cada mudança de nome (testes: corta ali).</summary>
    internal Action<string>? Step { get; set; }

    /// <summary>O conector que vale.</summary>
    public string Current(string id) => Path.Combine(root, id);

    /// <summary>Onde o novo chega.</summary>
    public string Next(string id) => Current(id) + Coming;

    /// <summary>O guardado.</summary>
    public string Previous(string id) => Current(id) + Kept;

    /// <summary>A versão em uso, inteira no disco; nulo = nenhuma.</summary>
    public ReleaseVersion? VersionOf(string id) => PackageList.Read(Current(id), id)?.Version;

    /// <summary>A versão guardada; nulo = nenhuma.</summary>
    public ReleaseVersion? PreviousOf(string id) => PackageList.Read(Previous(id), id)?.Version;

    /// <summary>O primeiro arquivo que falta ou mudou desde que foi baixado; nulo = tudo certo.</summary>
    public string? FirstWrong(string id) => PackageList.Read(Current(id), id) is { } list ? list.FirstWrong(Current(id)) : PackageList.FileName;

    /// <summary>Põe o que chegou no lugar do atual, que fica guardado.</summary>
    public void Swap(string id)
    {
        Remove(Leaving, id);
        if (Directory.Exists(Current(id)))
        {
            // O guardado só sai depois que o novo entrou.
            if (Directory.Exists(Previous(id)))
            {
                Move(Previous(id), Current(id) + Leaving);
            }

            Move(Current(id), Previous(id));
        }

        Move(Next(id), Current(id));
        Remove(Leaving, id);
    }

    /// <summary>Volta para o guardado: ele vale, e o atual fica guardado.</summary>
    public void Back(string id)
    {
        if (PackageList.Read(Previous(id), id) is not { } list || list.FirstWrong(Previous(id)) is not null)
        {
            throw new UpdateException("A versão guardada não está mais inteira.");
        }

        Remove(Coming, id);
        Move(Previous(id), Next(id));
        Swap(id);
    }

    /// <summary>Arruma o que uma queda deixou pela metade. Chame ao abrir, antes de ler os conectores.</summary>
    public void Recover()
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        var ids = Directory.GetDirectories(root).Select(d => Path.GetFileName(d).Split('.')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var id in ids)
        {
            try
            {
                if (!Directory.Exists(Current(id)) && Directory.Exists(Previous(id)))
                {
                    Directory.Move(Previous(id), Current(id));
                }

                if (!Directory.Exists(Previous(id)))
                {
                    // O guardado estava saindo (atualização) ou entrando (volta) quando parou.
                    var kept = new[] { Leaving, Coming }.Select(s => Current(id) + s).FirstOrDefault(d => PackageList.Read(d, id) is { } l && l.FirstWrong(d) is null);
                    if (kept is not null && Directory.Exists(Current(id)))
                    {
                        Directory.Move(kept, Previous(id));
                    }
                }

                Remove(Coming, id);
                Remove(Leaving, id);
                File.Delete(Next(id) + ".zip");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // em uso: fica para a próxima abertura
            }
        }
    }

    private void Remove(string suffix, string id) => ReleaseSource.Remove(Current(id) + suffix);

    private void Move(string from, string to)
    {
        Step?.Invoke(Path.GetFileName(to));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(100); // o antivírus lê o que acabou de chegar
            }
        }
    }
}
