// Confere um conector com o mesmo código que o ModBridge usa para baixá-lo.
//   manifesto <pasta>...             cada pasta tem um manifest.json que o ModBridge aceita, e nenhum jogo se repete
//   pacote <zip> <ficha> <pasta>     o pacote e a ficha de uma versão, como chegariam à pessoa; extrai na pasta
//   catalogo <arquivo>               o catálogo inteiro, sem nenhum jogo recusado
using System.Text;
using ModBridge.Installers;
using ModBridge.Runtime.Updates;

Console.OutputEncoding = Encoding.UTF8;
try
{
    switch (args)
    {
        case ["manifesto", .. { Length: > 0 } folders]:
            var seen = new List<ConnectorManifest>();
            foreach (var folder in folders)
            {
                var (manifest, refusal) = ConnectorReader.Read(folder, "0.0.0");
                Require(manifest is not null, $"{folder}: {refusal}");
                Require(manifest!.Id == Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))), $"{folder}: a pasta tem de se chamar \"{manifest.Id}\", como o `id` do manifesto.");
                Require(seen.TrueForAll(m => m.Game != manifest.Game && m.Id != manifest.Id), $"{folder}: o jogo \"{manifest.Game}\" já existe.");
                seen.Add(manifest);
                Console.WriteLine($"ok {manifest.Id} ({manifest.Kind})");
            }

            break;

        case ["pacote", var zip, var card, var folder]:
            var game = Whole(card).Games.Single();
            var version = game.Versions.Single();
            Require(new FileInfo(zip).Length == version.Size && PackageList.HashOf(File.ReadAllBytes(zip)) == version.Sha256, "O pacote não é o da ficha.");
            using (var source = new ConnectorSource())
            {
                var manifest = source.Open(game.Id, version.Version, zip, folder, version.Needs.ModBridge, CancellationToken.None);
                Require(manifest.Game == game.Game && manifest.Name == game.Name, "A ficha e o manifesto do pacote dizem jogos diferentes.");
                Console.WriteLine($"ok {manifest.Id} {manifest.Version}, para o ModBridge {version.Needs.ModBridge} ou mais novo");
            }

            break;

        case ["catalogo", var file]:
            var catalog = Whole(file);
            Require(catalog.Number > 0, "O catálogo está sem número.");
            Console.WriteLine($"ok catálogo {catalog.Number}: {string.Join(", ", catalog.Games.Select(g => $"{g.Id} {string.Join(" e ", g.Versions.Select(v => v.Version))}"))}");
            break;

        default:
            Console.Error.WriteLine("uso: manifesto <pasta>... | pacote <zip> <ficha> <pasta> | catalogo <arquivo>");
            return 2;
    }

    return 0;
}
catch (Exception ex) when (ex is InvalidDataException or UpdateException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("recusado: " + ex.Message);
    return 1;
}

static ConnectorCatalog Whole(string file)
{
    var catalog = ConnectorCatalog.Parse(File.ReadAllBytes(file));
    Require(catalog.Refused.Count == 0, string.Join('\n', catalog.Refused.Select(r => $"{r.Folder}: {r.Reason}")));
    foreach (var game in catalog.Games)
    {
        foreach (var version in game.Versions)
        {
            // O jogo aparece na tela por este manifesto, antes de baixar.
            Require(ConnectorReader.FromCatalog(version.Manifest, "0.0.0") is { } m && m.Id == game.Id && m.Game == game.Game && m.Version == version.Version,
                $"{game.Id} {version.Version}: o manifesto do catálogo não vale.");
        }
    }

    return catalog;
}

static void Require(bool ok, string why)
{
    if (!ok)
    {
        throw new InvalidDataException(why);
    }
}
