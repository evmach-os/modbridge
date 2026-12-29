using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModBridge.Llm;
using ModBridge.Runtime.Updates;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Atualização do ModBridge: versões, um GitHub de mentira neste computador e a troca, cortada em cada passo.</summary>
public sealed class UpdatesTests : IDisposable
{
    private readonly string _dir = TestUtil.NewTempDirectory("atualiza");
    private readonly FakeGitHub _github = new();

    public void Dispose()
    {
        _github.Dispose();
        TestUtil.TryDelete(_dir);
    }

    // ------------------------------------------------------------------ versões

    [Fact]
    public void AsVersoesFicamEmOrdem()
    {
        string[] order = ["0.0.0-dev", "0.8.0-beta.2", "0.8.0-beta.10", "0.8.0-rc.1", "0.8.0", "0.8.0-3-gabc1234", "0.8.9", "0.8.10", "0.9.0-beta.1", "0.9.0-beta.1-2-gabc1234", "0.9.0", "0.10.0", "1.0.0"];
        for (var i = 1; i < order.Length; i++)
        {
            Assert.True(ReleaseVersion.Parse(order[i]).CompareTo(ReleaseVersion.Parse(order[i - 1])) > 0, $"{order[i]} > {order[i - 1]}");
        }

        Assert.Equal(ReleaseVersion.Parse("v0.9.0"), ReleaseVersion.Parse("0.9.0+abc"));
    }

    [Theory]
    [InlineData("0.8.0", false, true)]
    [InlineData("0.9.0-beta.1", true, true)]
    [InlineData("0.8.0-3-gabc1234", false, false)]
    [InlineData("0.9.0-beta.1-3-gabc1234", true, false)]
    [InlineData("0.0.0-dev", true, false)]
    public void SabeOQueEBetaEOQueFoiPublicado(string text, bool beta, bool published)
    {
        var version = ReleaseVersion.Parse(text);
        Assert.Equal((beta, published), (version.IsBeta, version.IsPublished));
        Assert.Equal(text, version.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("0.9")]
    [InlineData("0.9.0/../..")]
    [InlineData("0.9.0?x=1")]
    [InlineData("https://exemplo.com/0.9.0")]
    [InlineData("9999999999.0.0")]
    public void OQueNaoEVersaoERecusado(string text) => Assert.Null(ReleaseVersion.TryParse(text));

    [Theory]
    [InlineData("0.8.0", false, "0.8.10")]
    [InlineData("0.8.0", true, "0.9.0-beta.1")]
    [InlineData("0.9.0-alfa.1", false, "0.9.0-beta.1")]
    [InlineData("0.8.10", false, null)]
    [InlineData("0.8.10-2-gabc1234", false, null)]
    public void SoAvisaBetaAQuemQuer(string running, bool betas, string? expected)
    {
        var known = new[] { "0.8.10", "0.9.0-beta.1", "0.8.9", "lixo" }.Select(v => new KnownRelease(v, default, "", 1));
        Assert.Equal(expected, Updater.Newest(known, ReleaseVersion.Parse(running), betas)?.Version);
    }

    /// <summary>Uma beta entregue por fora, sem release: a estável de antes nunca é oferecida; a próxima beta e a final dela, sim.</summary>
    [Theory]
    [InlineData("0.8.1-beta.3", "0.8.0", null)]
    [InlineData("0.8.1-beta.3", "0.8.0 0.8.1-beta.2 0.8.1-beta.3", null)]
    [InlineData("0.8.1-beta.3", "0.8.0 0.8.1-beta.10", "0.8.1-beta.10")]
    [InlineData("0.8.1-beta.3", "0.8.0 0.8.1-beta.10 0.8.1", "0.8.1")]
    [InlineData("0.8.0", "0.8.0 0.8.1-beta.1", null)]
    public void UmaBetaNuncaERebaixada(string running, string published, string? expected) => Assert.Equal(
        expected, Updater.Newest(published.Split(' ').Select(v => new KnownRelease(v, default, "", 1)), ReleaseVersion.Parse(running), betas: false)?.Version);

    // ------------------------------------------------------------------ ver

    [Fact]
    public async Task AchaANovaAvisaEObedeceIgnorarEDepois()
    {
        _github.Publish("0.8.0");
        _github.Publish("0.9.0", notes: "## Novo\n* <b>coisa</b>");
        _github.Publish("0.9.1", zip: false); // a CI ainda não anexou o pacote
        using var updater = New("0.8.0");
        Assert.True(updater.IsDue);

        await updater.CheckAsync(TestUtil.Ct);

        Assert.Equal(("0.9.0", true, false), (updater.Newer?.Version, updater.ShouldTell, updater.IsDue));
        Assert.Equal("ModBridge", _github.UserAgent);
        Assert.Equal("0.9.0", Assert.Single(updater.Changes(ReleaseVersion.Parse("0.9.0"))).Version);
        updater.Store.Change(s => s with { Ignored = "0.9.0" });
        Assert.False(updater.ShouldTell);
        updater.Store.Change(s => s with { Ignored = "", LaterUntil = DateTimeOffset.UtcNow.AddHours(1) });
        Assert.False(updater.ShouldTell);
    }

    [Fact]
    public async Task ComAMesmaVersaoEstaEmDia()
    {
        _github.Publish("0.9.0");
        using var updater = New("0.9.0");
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Null(updater.Newer);
    }

    [Fact]
    public async Task NoLimiteDoGitHubEsperaAHoraQueElePediu()
    {
        _github.LimitUntil = DateTimeOffset.UtcNow.AddHours(3);
        using var updater = New("0.8.0");
        var ex = await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(TestUtil.Ct));
        Assert.Contains("esperar", ex.Message);
        Assert.InRange(updater.Store.State.NextCheck, DateTimeOffset.UtcNow.AddHours(2.9), DateTimeOffset.UtcNow.AddHours(3.1));
    }

    [Fact]
    public async Task SemInternetTentaDepoisEmSilencio()
    {
        using var updater = New("0.8.0");
        _github.Dispose();
        await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(TestUtil.Ct));
        Assert.False(updater.IsDue);
        Assert.True(updater.Store.State.NextCheck <= DateTimeOffset.UtcNow + Updater.Retry);
    }

    // ------------------------------------------------------------------ baixar

    [Fact]
    public async Task BaixaConfereEExtrai()
    {
        _github.Publish("0.9.0");
        var seen = new List<long>();
        var list = await FetchAsync("0.9.0", progress: new Report(seen.Add));
        Assert.Equal("0.9.0", list.Version.ToString());
        Assert.Null(list.FirstWrong(Path.Combine(_dir, "nova")));
        Assert.Equal(_github.SizeOf("0.9.0"), seen[^1]);
        Assert.False(File.Exists(Path.Combine(_dir, "nova.zip")));
    }

    [Theory]
    [InlineData("corrompido", "soma")]
    [InlineData("curto", "tamanho")]
    [InlineData("comprido", "tamanho")]
    [InlineData("soma de outro", "somas")]
    [InlineData("não é zip", "estragado")]
    [InlineData("caminho para fora", "onde não devia")]
    [InlineData("caminho com barra invertida", "onde não devia")]
    [InlineData("pasta dos dados", "onde não devia")]
    [InlineData("caminho absoluto", "onde não devia")]
    [InlineData("arquivo a mais", "não confere")]
    [InlineData("arquivo trocado", "não confere")]
    [InlineData("sem lista", "à mão")]
    [InlineData("lista de outra versão", "não confere")]
    [InlineData("para fora do GitHub", "fora do GitHub")]
    public async Task PacoteRuimERecusadoENadaFica(string flaw, string reason)
    {
        _github.Publish("0.9.0", flaw: flaw);
        var ex = await Assert.ThrowsAsync<UpdateException>(() => FetchAsync("0.9.0"));
        Assert.Contains(reason, ex.Message);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task ComODiscoCheioNemComeca()
    {
        _github.Publish("0.9.0");
        var ex = await Assert.ThrowsAsync<UpdateException>(() => FetchAsync("0.9.0", free: 1000));
        Assert.Contains("Falta espaço", ex.Message);
    }

    [Fact]
    public async Task CancelarNaoDeixaNada()
    {
        _github.Publish("0.9.0");
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FetchAsync("0.9.0", progress: new Report(_ => stop.Cancel()), ct: stop.Token));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task ComChaveSoEntraOQueEstaAssinado()
    {
        using var ours = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = ours.ExportSubjectPublicKeyInfoPem();
        _github.Publish("0.9.0");
        _github.Publish("0.9.1", signer: other);
        _github.Publish("0.9.2", signer: ours);
        Assert.Contains("não tem a assinatura", (await Assert.ThrowsAsync<UpdateException>(() => FetchAsync("0.9.0", key: key))).Message);
        Assert.Contains("não é do ModBridge", (await Assert.ThrowsAsync<UpdateException>(() => FetchAsync("0.9.1", key: key))).Message);
        await FetchAsync("0.9.2", key: key);
        using var source = new ReleaseSource(_github.Address) { PublicKey = key };
        Assert.Equal(["0.9.2", "0.9.1"], (await source.ListAsync(TestUtil.Ct)).Select(r => r.Version.ToString())); // sem assinatura, nem aparece
        Assert.Empty(PackageSignature.PublicKey); // desligada até a pessoa criar a chave
    }

    [Fact]
    public async Task OQueNaoAbreNesteComputadorNaoFicaPronto()
    {
        _github.Publish("0.9.0"); // o "programa" do pacote de mentira não é um executável
        using var updater = New("0.8.0");
        var ex = await Assert.ThrowsAsync<UpdateException>(() => updater.PrepareAsync(ReleaseVersion.Parse("0.9.0"), null, TestUtil.Ct));
        Assert.Contains("não deixou abrir", ex.Message);
        Assert.Null(updater.Folder.NextVersion);
        await Assert.ThrowsAsync<UpdateException>(() => updater.PrepareAsync(ReleaseVersion.Parse("0.7.0"), null, TestUtil.Ct));
    }

    // ------------------------------------------------------------------ trocar

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrocaSoOQueVeioDoPacoteEVolta(bool noLinks)
    {
        var folder = Installed(noLinks);

        folder.Swap();

        Assert.Equal("programa 0.9.0", Text("ModBridge.exe"));
        Assert.Equal("licença 0.9.0", Text("LICENSE"));
        Assert.Equal("novo", Text("NOVO.txt"));
        Assert.False(File.Exists(Here("VELHO.txt")));
        AssertPersonal();
        Assert.Equal("0.9.0", PackageList.Read(_dir)!.Version.ToString());

        var after = new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse("0.9.0")) { NoLinks = noLinks };
        Assert.Null(after.Recover());
        Assert.Equal("0.8.0", after.PreviousVersion?.ToString());
        after.TakePrevious();
        after.Swap();

        AssertOld();
        Assert.Equal("0.9.0", new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse("0.8.0")).PreviousVersion?.ToString());
    }

    /// <summary>Corta a energia antes de cada passo; ao abrir de novo, ou está tudo na antiga ou tudo na nova.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CortadaEmQualquerPassoUmaVersaoInteiraAbre(bool noLinks)
    {
        var steps = new List<string>();
        var whole = Installed(noLinks);
        whole.Step = steps.Add;
        whole.Swap();
        Assert.True(steps.Count >= 10);

        for (var cut = 0; cut < steps.Count; cut++)
        {
            TestUtil.TryDelete(_dir);
            var folder = Installed(noLinks);
            var left = cut;
            folder.Step = _ =>
            {
                if (left-- == 0)
                {
                    throw new PowerCut();
                }
            };
            Assert.Throws<PowerCut>(folder.Swap);

            var program = Text("ModBridge.exe");
            var version = program.Split(' ')[1];
            new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse(version)) { NoLinks = noLinks }.Recover();

            if (version == "0.8.0")
            {
                AssertOld();
            }
            else
            {
                Assert.Equal(("licença 0.9.0", "novo", false), (Text("LICENSE"), Text("NOVO.txt"), File.Exists(Here("VELHO.txt"))));
                Assert.Equal("0.9.0", PackageList.Read(_dir)!.Version.ToString());
                AssertPersonal();
            }

            Assert.False(File.Exists(Here(".atualizacao", "troca.json")), steps[cut]);
        }
    }

    [Fact]
    public void ArquivoPresoDesfazEAAntigaContinua()
    {
        var folder = Installed(false);
        using (new FileStream(Here("LICENSE"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("A versão atual continua", Assert.Throws<UpdateException>(folder.Swap).Message);
        }

        Assert.Null(new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse("0.8.0")).Recover());
        AssertOld();
        folder.Swap(); // solto, a mesma versão pronta serve
        Assert.Equal("programa 0.9.0", Text("ModBridge.exe"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OProgramaAbertoETrocadoSemFechar(bool noLinks)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "é o Windows que segura o programa aberto");
        var folder = Installed(noLinks);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        File.Copy(Path.Combine(system, "ping.exe"), Here("ModBridge.exe"), overwrite: true);
        using var open = Process.Start(new ProcessStartInfo(Here("ModBridge.exe"), "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            folder.Swap();
            Assert.Equal("programa 0.9.0", Text("ModBridge.exe"));
            Assert.False(open.HasExited);

            // Volta com o programa antigo ainda aberto, como quando a versão nova não abre.
            folder.TakePrevious();
            folder.Swap();
            Assert.Equal(PackageList.HashOf(Path.Combine(system, "ping.exe")), PackageList.HashOf(Here("ModBridge.exe")));
            AssertPersonal();
        }
        finally
        {
            open.Kill();
            open.WaitForExit();
        }

        new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse("0.8.0")).Recover();
        Assert.Empty(Directory.GetFiles(Here(".atualizacao"), "lixo-*"));
    }

    /// <summary>Trocar no meio derrubaria a partida ou o trabalho da IA: espera, com tudo no lugar, e segue quando termina.</summary>
    [Theory]
    [InlineData("entrando na sala", "entrar na sala")]
    [InlineData("na sala", "Saia da sala")]
    [InlineData("IA escrevendo", "Espere a IA")]
    [InlineData("IA com pedido na fila", "Espere a IA")]
    [InlineData("IA carregando o modelo", "Espere a IA")]
    [InlineData("jogo", "Feche Jogo")]
    public void EsperaASalaAIAEOJogo(string doing, string reason)
    {
        var folder = Installed(false);
        var ai = AiStatus.Closed(null) with
        {
            Queued = doing == "IA com pedido na fila" ? 1 : 0,
            Models = [new LlmModel("m", doing == "IA carregando o modelo" ? "Carregando" : "NaVram", "gpu:0", true, false, false, false, false)],
        };
        var hold = new SwapHold(
            () => new SwapFacts(doing == "entrando na sala", doing == "na sala", doing == "IA escrevendo", doing.Length == 0 ? AiStatus.Closed(null) : ai), () => doing == "jogo" ? "Jogo" : null);

        Assert.Contains(reason, Assert.Throws<UpdateException>(() => hold.Enter(folder.Swap)).Message);
        AssertOld();

        doing = "";
        Assert.Null(hold.Why());
        hold.Enter(folder.Swap);
        Assert.Equal("programa 0.9.0", Text("ModBridge.exe"));
        AssertPersonal();
    }

    [Fact]
    public void SemListaAntigaSoOProgramaETrocado()
    {
        var folder = Installed(false);
        File.Delete(Here(PackageList.FileName));
        folder.Swap();
        Assert.Equal(("programa 0.9.0", "licença 0.8.0", "novo"), (Text("ModBridge.exe"), Text("LICENSE"), Text("NOVO.txt")));
    }

    [Fact]
    public void AVersaoProntaQueMudouNaoEntra()
    {
        var folder = Installed(false);
        File.AppendAllText(Path.Combine(folder.Next, "ModBridge.exe"), "x");
        Assert.Contains("não está mais inteira", Assert.Throws<UpdateException>(folder.Swap).Message);
        AssertOld();
    }

    [Fact]
    public void ApagaSoAsExtracoesDeAntesDaAnterior()
    {
        using var updater = New("0.8.0");
        string[] dirs = [.. new[] { "a", "b", "c" }.Select(n => Directory.CreateDirectory(Path.Combine(_dir, "net", n)).FullName)];
        var other = Directory.CreateDirectory(Path.Combine(_dir, "net", "de-outro")).FullName;
        Array.ForEach(dirs, updater.TidyExtracted);
        Assert.Equal([false, true, true, true], new[] { dirs[0], dirs[1], dirs[2], other }.Select(Directory.Exists));
    }

    // ------------------------------------------------------------------ utilidades

    private string Here(params string[] name) => Path.Combine([_dir, .. name]);

    private string Text(string name) => File.ReadAllText(Here(name));

    private void AssertOld()
    {
        Assert.Equal(("programa 0.8.0", "licença 0.8.0", "velho", false), (Text("ModBridge.exe"), Text("LICENSE"), Text("VELHO.txt"), File.Exists(Here("NOVO.txt"))));
        Assert.Equal("0.8.0", PackageList.Read(_dir)!.Version.ToString());
        AssertPersonal();
    }

    private void AssertPersonal() => Assert.Equal(
        ("mudei", "meu", "projeto"), (Text("LEIA-ME.txt"), Text("meu.txt"), File.ReadAllText(Here("dados", "projeto.txt"))));

    /// <summary>A 0.8.0 instalada, com coisas da pessoa, e a 0.9.0 esperando.</summary>
    private ProgramFolder Installed(bool noLinks)
    {
        Fill(_dir, "0.8.0", new() { ["ModBridge.exe"] = "programa 0.8.0", ["LICENSE"] = "licença 0.8.0", ["LEIA-ME.txt"] = "leia 0.8.0", ["VELHO.txt"] = "velho" });
        File.WriteAllText(Here("LEIA-ME.txt"), "mudei");
        File.WriteAllText(Here("meu.txt"), "meu");
        Directory.CreateDirectory(Here("dados"));
        File.WriteAllText(Here("dados", "projeto.txt"), "projeto");
        var folder = new ProgramFolder(Here("ModBridge.exe"), ReleaseVersion.Parse("0.8.0")) { NoLinks = noLinks };
        Fill(folder.Next, "0.9.0", new() { ["ModBridge.exe"] = "programa 0.9.0", ["LICENSE"] = "licença 0.9.0", ["LEIA-ME.txt"] = "leia 0.9.0", ["NOVO.txt"] = "novo", ["meu.txt"] = "do pacote" });
        return folder;
    }

    internal static void Fill(string directory, string version, Dictionary<string, string> files)
    {
        Directory.CreateDirectory(directory);
        foreach (var (name, text) in files)
        {
            File.WriteAllText(Path.Combine(directory, name), text);
        }

        new PackageList(ReleaseVersion.Parse(version), files.ToDictionary(f => f.Key, f => PackageList.HashOf(Path.Combine(directory, f.Key))!)).Write(directory);
    }

    private Updater New(string running)
    {
        var version = ReleaseVersion.Parse(running);
        Directory.CreateDirectory(Here("programa"));
        return new Updater(new ReleaseSource(_github.Address), new ProgramFolder(Here("programa", "ModBridge.exe"), version), new UpdateStore(Here("atualizacao.json")), version);
    }

    private async Task<PackageList> FetchAsync(string version, IProgress<long>? progress = null, long free = long.MaxValue / 2, string key = "", CancellationToken? ct = null)
    {
        using var source = new ReleaseSource(_github.Address) { FreeSpace = _ => free, PublicKey = key };
        var release = await source.FindAsync(ReleaseVersion.Parse(version), TestUtil.Ct);
        return await source.FetchAsync(release!, Here("nova"), progress, ct ?? TestUtil.Ct);
    }

    private sealed class PowerCut : Exception;

    private sealed class Report(Action<long> action) : IProgress<long>
    {
        void IProgress<long>.Report(long value) => action(value);
    }

    /// <summary>As mesmas rotas e o mesmo formato do GitHub, com releases montadas na hora.</summary>
    private sealed class FakeGitHub : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly Dictionary<string, byte[]> _files = [];
        private readonly List<object> _releases = [];

        public FakeGitHub()
        {
            for (var tries = 0; ; tries++)
            {
                Address = new Uri($"http://127.0.0.1:{Random.Shared.Next(20000, 60000)}/");
                _listener = new();
                try
                {
                    _listener.Prefixes.Add(Address.AbsoluteUri);
                    _listener.Start();
                    break;
                }
                catch (HttpListenerException) when (tries < 20)
                {
                    // porta ocupada: outra
                }
            }

            _ = Task.Run(ServeAsync);
        }

        public Uri Address { get; }

        public string? UserAgent { get; private set; }

        public DateTimeOffset? LimitUntil { get; set; }

        public void Dispose() => _listener.Close();

        public long SizeOf(string version) => _files[$"/evmach-os/modbridge/releases/download/v{version}/ModBridge-{version}-windows-x64.zip"].Length;

        public void Publish(string version, string notes = "", bool zip = true, string flaw = "", ECDsa? signer = null)
        {
            var name = $"ModBridge-{version}-windows-x64";
            var files = new Dictionary<string, string> { ["ModBridge.exe"] = "programa " + version, ["LICENSE"] = "licença" };
            var list = new StringBuilder($"# ModBridge {(flaw == "lista de outra versão" ? "0.1.0" : version)}\n");
            foreach (var (file, text) in files)
            {
                list.Append($"{Sha(Encoding.UTF8.GetBytes(text))}  {file}\n");
            }

            var entries = files.ToDictionary(f => $"{name}/{f.Key}", f => f.Value);
            if (flaw != "sem lista")
            {
                entries[$"{name}/PACOTE.txt"] = list.ToString();
            }

            var extra = flaw switch
            {
                "caminho para fora" => $"{name}/../../fora.txt",
                "caminho com barra invertida" => $@"{name}\..\fora.txt",
                "pasta dos dados" => $"{name}/dados/studio.json",
                "caminho absoluto" => "C:/fora.txt",
                "arquivo a mais" => $"{name}/a-mais.txt",
                _ => null,
            };
            if (extra is not null)
            {
                entries[extra] = "x";
            }

            if (flaw == "arquivo trocado")
            {
                entries[$"{name}/LICENSE"] = "outra";
            }

            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, text) in entries)
                {
                    using var stream = archive.CreateEntry(path).Open();
                    stream.Write(Encoding.UTF8.GetBytes(text));
                }
            }

            var bytes = flaw == "não é zip" ? new byte[500] : memory.ToArray();
            var size = bytes.Length;
            var sums = Encoding.UTF8.GetBytes($"{Sha(bytes)}  {(flaw == "soma de outro" ? "outro" : name)}.zip\n");
            var served = flaw switch
            {
                "corrompido" => [.. bytes[..^1], (byte)(bytes[^1] ^ 1)],
                "curto" => bytes[..^10],
                "comprido" => [.. bytes, 1, 2, 3],
                _ => bytes,
            };

            var root = $"/evmach-os/modbridge/releases/download/v{version}/";
            var assets = new List<object> { new { name = "SHA256SUMS.txt", size = sums.Length } };
            _files[root + "SHA256SUMS.txt"] = sums;
            if (signer is not null)
            {
                assets.Add(new { name = PackageSignature.FileName, size = 96 });
                _files[root + PackageSignature.FileName] = Encoding.ASCII.GetBytes(Convert.ToBase64String(signer.SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
            }

            if (zip)
            {
                assets.Add(new { name = name + ".zip", size });
                _files[$"/baixar/{name}.zip"] = served;
                _files[root + name + ".zip"] = served;
                _files[root + name + ".zip>"] = Encoding.ASCII.GetBytes(flaw == "para fora do GitHub" ? "https://exemplo.com/" + name : $"/baixar/{name}.zip");
            }

            var release = new { tag_name = "v" + version, draft = false, prerelease = version.Contains('-'), published_at = "2026-12-29T02:40:45Z", body = notes, assets };
            _releases.Add(release);
            _files[$"/repos/evmach-os/modbridge/releases/tags/v{version}"] = JsonSerializer.SerializeToUtf8Bytes(release);
        }

        private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                var (request, response) = (context.Request, context.Response);
                UserAgent = request.UserAgent;
                var path = request.Url!.AbsolutePath;
                try
                {
                    if (LimitUntil is { } until)
                    {
                        response.StatusCode = 403;
                        response.Headers["x-ratelimit-reset"] = until.ToUnixTimeSeconds().ToString();
                    }
                    else if (_files.TryGetValue(path + ">", out var to))
                    {
                        response.StatusCode = 302;
                        response.Headers["Location"] = Encoding.ASCII.GetString(to);
                    }
                    else if (path == "/repos/evmach-os/modbridge/releases")
                    {
                        await response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(_releases));
                    }
                    else if (_files.TryGetValue(path, out var bytes))
                    {
                        await response.OutputStream.WriteAsync(bytes);
                    }
                    else
                    {
                        response.StatusCode = 404;
                    }

                    response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    // o teste desistiu do download
                }
            }
        }
    }
}
