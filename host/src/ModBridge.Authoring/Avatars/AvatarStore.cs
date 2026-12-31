using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModBridge.Esp;

namespace ModBridge.Authoring.Avatars;

/// <summary>De onde veio o modelo (vai junto do avatar e aparece no Studio).</summary>
/// <param name="Authors">Autores.</param>
/// <param name="Text">Texto de direitos e origem.</param>
/// <param name="LicenseUrl">Licença.</param>
/// <param name="AllowRedistribution">Pode ser distribuído?</param>
public sealed record AvatarCredits(IReadOnlyList<string> Authors, string Text, string LicenseUrl, bool AllowRedistribution);

/// <summary>Um avatar do usuário.</summary>
/// <param name="Name">Nome na lista de aparência (<c>companion.appearance</c>).</param>
/// <param name="FormId">Id do ARMO no <c>ModBridge.esp</c> (o ARMA é o seguinte; o terceiro fica reservado).</param>
/// <param name="Sex"><c>female</c> ou <c>male</c> (esqueleto).</param>
/// <param name="Slots">Slots de corpo cobertos.</param>
/// <param name="Credits">Créditos do modelo de origem.</param>
/// <param name="UpdatedAt">Última geração.</param>
public sealed record UserAvatar(
    string Name, uint FormId, string Sex, IReadOnlyList<int> Slots, AvatarCredits Credits, DateTimeOffset UpdatedAt);

/// <summary>Um objeto do usuário: um item do jogo, que se pega, larga e empurra.</summary>
/// <param name="Name">Nome nos scripts (<c>objeto:&lt;nome&gt;</c>).</param>
/// <param name="Title">Nome que aparece no jogo.</param>
/// <param name="FormId">Id do MISC no <c>ModBridge.esp</c>.</param>
/// <param name="Weight">Peso no inventário.</param>
/// <param name="Bounds">Limites em unidades do jogo (x1 y1 z1 x2 y2 z2).</param>
/// <param name="SizeM">Largura, profundidade e altura em metros.</param>
/// <param name="UpdatedAt">Última geração.</param>
public sealed record UserItem(
    string Name, string Title, uint FormId, double Weight, IReadOnlyList<int> Bounds, IReadOnlyList<double> SizeM, DateTimeOffset UpdatedAt)
{
    /// <summary>A forma no formato de <c>world.spawn</c>.</summary>
    public string FormKey => $"ModBridge.esp|0x{FormId:X6}";
}

/// <summary>
/// Os avatares e objetos do usuário (<c>&lt;dados&gt;/avatares</c>): os arquivos no formato da pasta <c>Data</c> do jogo, os créditos e os form
/// ids. O <c>ModBridge.esp</c> do jogo é a descrição do pacote mais estes avatares. Os ids do pacote (0x800–0x82E e 0x830) nunca
/// mudam, os do usuário começam em <see cref="FirstUserId"/>, e um id usado não volta a ser usado: os saves guardam esses números.
/// </summary>
public sealed class AvatarStore
{
    /// <summary>Primeiro form id dos avatares do usuário (abaixo dele, só o pacote).</summary>
    public const uint FirstUserId = 0x840;

    private const uint IdsPerAvatar = 3;
    private const string AvatarFolder = @"modbridge\avatar";
    private const string ItemFolder = @"modbridge\objeto";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _lock = new();

    private readonly Func<string?> _plugin;

    /// <summary>A pasta <c>avatares</c> dentro da pasta de dados do ModBridge.</summary>
    /// <param name="home">A pasta de dados.</param>
    /// <param name="plugin">A pasta com a descrição do plugin, no conector do jogo; nula = ele não está neste computador.</param>
    public AvatarStore(string home, Func<string?> plugin)
    {
        _plugin = plugin;
        Root = Path.Combine(home, "avatares");
    }

    /// <summary>A pasta dos avatares.</summary>
    public string Root { get; }

    /// <summary>Os arquivos no formato da pasta <c>Data</c> (<c>meshes</c>, <c>textures</c>).</summary>
    public string DataRoot => Path.Combine(Root, "Data");

    /// <summary>O <c>ModBridge.esp</c> com os avatares do usuário.</summary>
    public string EspFile => Path.Combine(Root, "ModBridge.esp");

    private string RegistryFile => Path.Combine(Root, "avatares.json");

    /// <summary>Os avatares do usuário, por nome.</summary>
    public IReadOnlyList<UserAvatar> List()
    {
        lock (_lock)
        {
            return Load().Avatars.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>A cena do Blender que gerou um avatar ou objeto (pode não existir: os enviados antes de guardar a cena).</summary>
    public string BlendFile(bool item, string name) => Path.Combine(Root, "blend", (item ? "objeto-" : "avatar-") + name + ".blend");

    /// <summary>Guarda a cena ao lado do avatar ou objeto, para editar depois.</summary>
    public void KeepBlend(bool item, string name, string source)
    {
        var target = BlendFile(item, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target + ".tmp", overwrite: true);
        File.Move(target + ".tmp", target, overwrite: true);
    }

    /// <summary>Os objetos do usuário, por nome.</summary>
    public IReadOnlyList<UserItem> Items()
    {
        lock (_lock)
        {
            return Load().Objects.OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>Os nomes de avatar que vêm no pacote.</summary>
    public IReadOnlyList<string> BundledNames() => _plugin() is null ? [] :
        Toml.Parse(Part("ModBridge.esp.toml")).Tables("armor")
            .Select(t => t.OptStr("name") ?? string.Empty)
            .Where(n => n.StartsWith("Avatar ", StringComparison.Ordinal))
            .Select(n => n[7..])
            .ToList();

    /// <summary>O nome no formato do jogo (minúsculas, números e <c>_</c>), conferido.</summary>
    /// <exception cref="AuthoringException">Vazio, longo demais ou usado por um avatar do pacote.</exception>
    public string CheckName(string? text)
    {
        var result = Plain(text);
        if (result.Length is 0 or > 32)
        {
            throw new AuthoringException("Dê um nome ao avatar, com letras e números (até 32).");
        }

        if (result == "default" || BundledNames().Contains(result, StringComparer.OrdinalIgnoreCase))
        {
            throw new AuthoringException($"\"{result}\" é um avatar que vem no ModBridge: escolha outro nome.");
        }

        return result;
    }

    /// <summary>O nome de um objeto nos scripts, tirado do nome que aparece no jogo.</summary>
    /// <exception cref="AuthoringException">Vazio ou longo demais.</exception>
    public static string CheckItemName(string? text)
    {
        var result = Plain(text);
        return result.Length is > 0 and <= 32 ? result : throw new AuthoringException("Dê um nome ao objeto, com letras e números (até 32).");
    }

    private static string Plain(string? text)
    {
        var plain = (text ?? string.Empty).Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var name = new StringBuilder();
        foreach (var c in plain.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                name.Append(c);
            }
            else if (name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }

        return name.ToString().Trim('_');
    }

    /// <summary>O id que o avatar tem ou vai ter (sem gravar nada).</summary>
    public uint IdFor(string name)
    {
        lock (_lock)
        {
            var registry = Load();
            return registry.Avatars.FirstOrDefault(a => a.Name == name)?.FormId ?? registry.NextId;
        }
    }

    /// <summary>
    /// Guarda um avatar recém-gerado (<paramref name="built"/> tem <c>meshes</c>, <c>textures</c> e o manifesto do mb-avatar) e refaz
    /// o <c>ModBridge.esp</c>. Um <c>&lt;nome&gt;.physics.json</c> que já existia ao lado do .nif é mantido se a geração nova não trouxer um.
    /// </summary>
    public UserAvatar Save(string name, string sex, string built, AvatarCredits? credits = null)
    {
        lock (_lock)
        {
            var registry = Load();
            var old = registry.Avatars.FirstOrDefault(a => a.Name == name);
            var id = old?.FormId ?? registry.NextId;
            if (id + IdsPerAvatar - 1 > EspBuilder.EslLast)
            {
                throw new AuthoringException("Não cabem mais avatares nem objetos no ModBridge.esp.");
            }

            var (slots, found) = ReadManifest(Path.Combine(built, "mb-avatar", name + ".json"));
            var avatar = new UserAvatar(name, id, sex, slots, credits ?? found, DateTimeOffset.Now);
            var next = registry with
            {
                NextId = Math.Max(registry.NextId, id + IdsPerAvatar),
                Avatars = [.. registry.Avatars.Where(a => a.Name != name), avatar],
            };
            var esp = BuildEsp(next.Avatars, next.Objects); // confere a descrição antes de mexer nos arquivos

            var meshes = Path.Combine(built, "meshes", AvatarFolder, name);
            var kept = Path.Combine(DataRoot, "meshes", AvatarFolder, name, name + ".physics.json");
            if (File.Exists(kept) && !File.Exists(Path.Combine(meshes, name + ".physics.json")))
            {
                File.Copy(kept, Path.Combine(meshes, name + ".physics.json"));
            }

            File.WriteAllText(Path.Combine(meshes, "CREDITOS.txt"), CreditsText(avatar), new UTF8Encoding(true));
            foreach (var kind in new[] { "meshes", "textures" })
            {
                Swap(Path.Combine(built, kind, AvatarFolder, name), Path.Combine(DataRoot, kind, AvatarFolder, name));
            }

            Commit(next, esp);
            return avatar;
        }
    }

    /// <summary>Tira um avatar da lista e apaga os arquivos dele (o id não é reaproveitado).</summary>
    public void Remove(string name)
    {
        lock (_lock)
        {
            var registry = Load();
            if (registry.Avatars.All(a => a.Name != name))
            {
                throw new AuthoringException($"Avatar não encontrado: {name}.");
            }

            var next = registry with { Avatars = registry.Avatars.Where(a => a.Name != name).ToList() };
            Commit(next, BuildEsp(next.Avatars, next.Objects));
            DeleteFiles(AvatarFolder, name);
            DeleteBlend(item: false, name);
        }
    }

    /// <summary>Guarda um objeto recém-gerado (<c>mb_avatar objeto</c>) e refaz o <c>ModBridge.esp</c>.</summary>
    public UserItem SaveItem(string title, double weight, string built)
    {
        var name = CheckItemName(title);
        lock (_lock)
        {
            var registry = Load();
            var id = registry.Objects.FirstOrDefault(i => i.Name == name)?.FormId ?? registry.NextId;
            if (id > EspBuilder.EslLast)
            {
                throw new AuthoringException("Não cabem mais avatares nem objetos no ModBridge.esp.");
            }

            UserItem item;
            try
            {
                using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(built, "mb-avatar", $"objeto-{name}.json")));
                item = new UserItem(
                    name, title.Trim(), id, weight,
                    manifest.RootElement.GetProperty("limites").EnumerateArray().Select(v => v.GetInt32()).ToList(),
                    manifest.RootElement.GetProperty("tamanho_m").EnumerateArray().Select(v => v.GetDouble()).ToList(),
                    DateTimeOffset.Now);
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new AuthoringException($"O mb-avatar não deixou o manifesto do objeto: {ex.Message}", ex);
            }

            var next = registry with { NextId = Math.Max(registry.NextId, id + 1), Items = [.. registry.Objects.Where(i => i.Name != name), item] };
            var esp = BuildEsp(next.Avatars, next.Objects);
            foreach (var kind in new[] { "meshes", "textures" })
            {
                Swap(Path.Combine(built, kind, ItemFolder, name), Path.Combine(DataRoot, kind, ItemFolder, name));
            }

            Commit(next, esp);
            return item;
        }
    }

    /// <summary>Tira um objeto da lista e apaga os arquivos dele (o id não é reaproveitado).</summary>
    public void RemoveItem(string name)
    {
        lock (_lock)
        {
            var registry = Load();
            if (registry.Objects.All(i => i.Name != name))
            {
                throw new AuthoringException($"Objeto não encontrado: {name}.");
            }

            var next = registry with { Items = registry.Objects.Where(i => i.Name != name).ToList() };
            Commit(next, BuildEsp(next.Avatars, next.Objects));
            DeleteFiles(ItemFolder, name);
            DeleteBlend(item: true, name);
        }
    }

    // Quem foi enviado antes de existir a cena guardada não tem nem a pasta (File.Delete reclamaria dela).
    private void DeleteBlend(bool item, string name)
    {
        var file = BlendFile(item, name);
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    private void DeleteFiles(string parent, string name)
    {
        foreach (var kind in new[] { "meshes", "textures" })
        {
            var folder = Path.Combine(DataRoot, kind, parent, name);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>Refaz o <c>ModBridge.esp</c> (depois de atualizar o ModBridge, a descrição do pacote pode ter mudado).</summary>
    public void RebuildEsp()
    {
        lock (_lock)
        {
            var registry = Load();
            Commit(registry, BuildEsp(registry.Avatars, registry.Objects));
        }
    }

    /// <summary>Os bytes do <c>ModBridge.esp</c>: a descrição do pacote mais <paramref name="avatars"/> e <paramref name="items"/>.</summary>
    public byte[] BuildEsp(IEnumerable<UserAvatar> avatars, IEnumerable<UserItem>? items = null)
    {
        var temp = Path.GetTempFileName();
        try
        {
            File.WriteAllText(temp, Part("vanilla.lock.toml"));
            var description = new StringBuilder(Part("ModBridge.esp.toml"));
            foreach (var avatar in avatars.OrderBy(a => a.FormId))
            {
                description.Append('\n').Append(Snippet(avatar));
            }

            foreach (var item in (items ?? []).OrderBy(i => i.FormId))
            {
                description.Append('\n').Append(Snippet(item));
            }

            return EspWriter.Write(EspBuilder.Build(Toml.Parse(description.ToString()), FormLock.Load(temp)));
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            throw new AuthoringException($"Não foi possível montar o ModBridge.esp: {ex.Message}", ex);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// ARMO + ARMA do avatar. Feminino leva o modelo nos dois campos; masculino, só no <c>male_model</c> (é por aí que o plugin
    /// sabe o esqueleto).
    /// </summary>
    private string Snippet(UserAvatar avatar)
    {
        var edid = "MB_UserAvatar_" + avatar.Name;
        var slots = string.Join(", ", avatar.Slots.Union([30, 31, 32]).Order());
        var model = $@"{AvatarFolder}\{avatar.Name}\{avatar.Name}.nif";
        var races = Toml.Parse(Part("ModBridge.esp.toml")).Tables("armor_addon").First().List("additional_races").Cast<string>();
        return $$"""
            [[armor]]
            id = 0x{{avatar.FormId:X3}}
            edid = "{{edid}}"
            name = "Avatar {{avatar.Name}}"
            flags = ["non_playable"]
            biped_slots = [{{slots}}]
            armor_type = "clothing"
            race = "DefaultRace"
            value = 0
            weight = 0.0
            addons = ["{{edid}}AA"]

            [[armor_addon]]
            id = 0x{{avatar.FormId + 1:X3}}
            edid = "{{edid}}AA"
            race = "DefaultRace"
            additional_races = [{{string.Join(", ", races.Select(r => $"\"{r}\""))}}]
            biped_slots = [{{slots}}]
            priority = { male = 0, female = 0 }
            weight_slider = { male = false, female = false }
            male_model = '{{model}}'
            {{(avatar.Sex == "male" ? "# sem female_model: esqueleto masculino" : $"female_model = '{model}'")}}

            """;
    }

    private static string Snippet(UserItem item)
    {
        // O plugin acha o objeto pela pasta do modelo; o título é livre, então só não pode quebrar o texto do TOML.
        var title = new string(item.Title.Select(c => c is '"' or '\\' ? '\'' : char.IsControl(c) ? ' ' : c).ToArray());
        return string.Create(CultureInfo.InvariantCulture, $"""
            [[misc]]
            id = 0x{item.FormId:X3}
            edid = "MB_UserItem_{item.Name}"
            name = "{title}"
            model = '{ItemFolder}\{item.Name}\{item.Name}.nif'
            bounds = [{string.Join(", ", item.Bounds)}]
            value = 0
            weight = {item.Weight:0.0###}

            """);
    }

    private static (IReadOnlyList<int> Slots, AvatarCredits Credits) ReadManifest(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var meta = root.GetProperty("modelo_meta");
            string Text(string name) => meta.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
            var authors = meta.TryGetProperty("authors", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(a => a.ToString()).ToList()
                : [];
            var free = meta.TryGetProperty("allowRedistribution", out var allow) && allow.ValueKind == JsonValueKind.True;
            return (root.GetProperty("slots").EnumerateArray().Select(s => s.GetInt32()).ToList(),
                new AvatarCredits(authors, Text("copyrightInformation"), Text("licenseUrl"), free));
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AuthoringException($"O mb-avatar não deixou o manifesto do avatar: {ex.Message}", ex);
        }
    }

    private static string CreditsText(UserAvatar avatar)
    {
        var c = avatar.Credits;
        return $"""
            Avatar {avatar.Name}
            Autores: {(c.Authors.Count > 0 ? string.Join(", ", c.Authors) : "não informados")}
            Origem: {(c.Text.Length > 0 ? c.Text : "não informada")}
            Licença: {(c.LicenseUrl.Length > 0 ? c.LicenseUrl : "não informada")}
            {(c.AllowRedistribution ? "Pode ser distribuído com estes créditos." : "NÃO distribua: a origem do modelo não permite ou não foi informada.")}
            Convertido para o jogo pelo ModBridge (mb-avatar).
            """;
    }

    /// <summary>Troca a pasta de destino pela nova sem deixar o avatar pela metade.</summary>
    private static void Swap(string source, string target)
    {
        var old = target + ".antigo";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Directory.Exists(old))
        {
            Directory.Delete(old, recursive: true);
        }

        var had = Directory.Exists(target);
        if (had)
        {
            Directory.Move(target, old);
        }

        try
        {
            CopyTree(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            if (had)
            {
                Directory.Move(old, target);
            }

            throw new AuthoringException($"Não foi possível guardar os arquivos: {ex.Message}", ex);
        }

        if (had)
        {
            Directory.Delete(old, recursive: true);
        }
    }

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private string Part(string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(_plugin() ?? throw new AuthoringException("Baixe o conector do jogo na tela Jogar: é nele que os avatares entram."), name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não foi possível ler o {name} do conector: {ex.Message}", ex);
        }
    }

    private Registry Load()
    {
        if (!File.Exists(RegistryFile))
        {
            return new Registry(FirstUserId, []);
        }

        try
        {
            return JsonSerializer.Deserialize<Registry>(File.ReadAllText(RegistryFile), s_json) ?? throw new JsonException("vazio");
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // Recomeçar do zero reusaria ids que os saves já guardam.
            throw new AuthoringException($"A lista de avatares está ilegível ({RegistryFile}): {ex.Message}", ex);
        }
    }

    private void Commit(Registry registry, byte[] esp)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(EspFile + ".tmp", esp);
        File.Move(EspFile + ".tmp", EspFile, overwrite: true);
        File.WriteAllText(RegistryFile + ".tmp", JsonSerializer.Serialize(registry, s_json));
        File.Move(RegistryFile + ".tmp", RegistryFile, overwrite: true);
    }

    private sealed record Registry(uint NextId, IReadOnlyList<UserAvatar> Avatars, IReadOnlyList<UserItem>? Items = null)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public IReadOnlyList<UserItem> Objects => Items ?? [];
    }
}
