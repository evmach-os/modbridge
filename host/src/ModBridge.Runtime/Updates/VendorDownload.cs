using System.Security.Cryptography;
using System.Text;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// Os arquivos de um fabricante (NVIDIA ou Intel), baixados direto do repositório dele para a pasta de dados do jogo, depois de a pessoa aceitar
/// a licença dele. Nada disso passa por nós nem vai no pacote. A versão é fixa: só entram exatamente os bytes que já conferimos, com a
/// assinatura do fabricante. Ao trocar uma versão: conferir as assinaturas, ler a licença e testar nos jogos.
/// </summary>
public sealed class VendorDownload : IDisposable
{
    private const string License = "LICENSE.txt";

    /// <summary>De onde vem. <paramref name="Folder"/>: a pasta dos arquivos, com a barra no fim.</summary>
    internal sealed record Source(string Name, string Repository, string Version, string Folder);

    /// <summary>Um arquivo de lá.</summary>
    internal sealed record Item(string Name, long Size, string Sha256);

    private static readonly Source s_nvidia = new("NVIDIA", "NVIDIA/DLSS", "310.9.16", "lib/Windows_x86_64/rel/");
    private static readonly Source s_intel = new("Intel", "intel/xess", "3.0.2", "bin/");

    private static readonly Item[] s_dlss =
    [
        new("nvngx_dlss.dll", 58_956_912, "d00b5b0ab29c3ca101b70c3a5ecb3a01b7ef33766a3383a28a18623083e6123e"),
        new("nvngx_dlssg.dll", 7_506_544, "8d59d49b36410dd6b62fef2503a5871d347415bd85d943fa0848563a95dd50c7"),
    ];

    private static readonly Item[] s_xess =
    [
        new("libxell.dll", 415_368, "d2030dcd694fda8f2ec7e044b13e6db8f0b56d4ba9113a5efad334e3f3ded8c7"),
        new("libxess_fg.dll", 22_957_432, "ec5e0c65e075570c6ede72618bb666d0be0c2e10b2ea9762c0fe8cb8e375ab27"),
    ];

    private readonly Source _source;
    private readonly GitHubFiles _github;
    private readonly IReadOnlyList<Item> _files;

    internal VendorDownload(Source source, IReadOnlyList<Item> files, Uri? test = null) =>
        (_source, _github, _files) = (source, new GitHubFiles(source.Repository, test), files);

    /// <summary>O DLSS, da NVIDIA.</summary>
    public static VendorDownload Nvidia() => new(s_nvidia, s_dlss);

    /// <summary>Os quadros gerados do XeSS e a baixa latência deles, da Intel.</summary>
    public static VendorDownload Intel() => new(s_intel, s_xess);

    /// <summary>A versão que se baixa.</summary>
    public string Version => _source.Version;

    private string At(string path) => _github.Raw("v" + Version, path);

    /// <summary>Quanto se baixa para estes arquivos, em bytes.</summary>
    public long SizeOf(IEnumerable<string> names) => _files.Where(f => names.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).Sum(f => f.Size);

    /// <summary>A licença desta versão, como o fabricante a publica, e a soma dela, que se devolve ao aceitar.</summary>
    public async Task<(string Text, string Sha256)> LicenseAsync(CancellationToken ct)
    {
        var bytes = await _github.BytesAsync(At(License), ct).ConfigureAwait(false);
        return (Encoding.UTF8.GetString(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>Põe em <paramref name="folder"/> os arquivos pedidos. Um que chegue diferente é descartado, e o que havia fica.</summary>
    /// <param name="names">Os que faltam.</param>
    /// <param name="accepted">A soma da licença que a pessoa leu e aceitou.</param>
    public async Task BringAsync(string folder, IReadOnlyCollection<string> names, string accepted, CancellationToken ct)
    {
        var (_, license) = await LicenseAsync(ct).ConfigureAwait(false);
        if (!string.Equals(license, accepted, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateException($"Para baixar estes arquivos é preciso aceitar a licença da {_source.Name}.");
        }

        Directory.CreateDirectory(folder);
        _github.NeedSpace(folder, SizeOf(names));
        foreach (var file in _files.Where(f => names.Contains(f.Name, StringComparer.OrdinalIgnoreCase)))
        {
            var temp = Path.Combine(folder, file.Name + ".baixando");
            try
            {
                var sum = await _github.DownloadAsync(At(_source.Folder + file.Name), temp, file.Size, null, ct).ConfigureAwait(false);
                if (sum != file.Sha256)
                {
                    throw new UpdateException($"O {file.Name} chegou diferente do que a {_source.Name} publicou e foi descartado. Tente de novo.");
                }

                File.Move(temp, Path.Combine(folder, file.Name), overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _github.Dispose();
}
