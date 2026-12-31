using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ModBridge.Installers;
using ModBridge.Protocol.V1;
using ModBridge.Runtime.Listening;
using ModBridge.Runtime.Speaking;
using ModBridge.Sdk;

namespace ModBridge.Runtime.Diagnostics;

/// <summary>Cor de um item.</summary>
public enum DiagnosticLevel
{
    /// <summary>Verde.</summary>
    Ok,

    /// <summary>Cinza: não atrapalha (jogo ausente, função desligada).</summary>
    Info,

    /// <summary>Amarelo.</summary>
    Warning,

    /// <summary>Vermelho.</summary>
    Error,
}

/// <summary>Um item do diagnóstico.</summary>
/// <param name="Id">Nome estável.</param>
/// <param name="Group">Seção da tela.</param>
/// <param name="Level">Cor.</param>
/// <param name="Title">O que foi conferido.</param>
/// <param name="Text">Uma frase simples: o que há e o que fazer.</param>
/// <param name="Fix">Conserto seguro (<c>restartBridge</c>, <c>startMotor</c>, <c>updateMod:jogo</c>) ou tela a abrir
/// (<c>open:games</c>, <c>open:ai</c>, <c>open:audio</c>); nulo = nenhum.</param>
/// <param name="FixLabel">Texto do botão.</param>
public sealed record DiagnosticItem(
    string Id, string Group, DiagnosticLevel Level, string Title, string Text, string? Fix = null, string? FixLabel = null);

/// <summary>Um jogo conectado, no que o diagnóstico olha.</summary>
public sealed record DiagnosticSession(string Game, string GameVersion, uint Major, uint Minor, IReadOnlySet<string> Capabilities);

/// <summary>O que foi achado no computador, antes de virar cor e frase.</summary>
public sealed record DiagnosticFacts
{
    /// <summary>Estado do bridge.</summary>
    public required BridgeState Bridge { get; init; }

    /// <summary>Último erro do bridge.</summary>
    public string? BridgeError { get; init; }

    /// <summary>O bridge respondeu a uma chamada agora.</summary>
    public bool BridgeAnswers { get; init; }

    /// <summary>Portas do ModBridge ocupadas por outro programa (só conferido com o bridge parado).</summary>
    public IReadOnlyList<int> BusyPorts { get; init; } = [];

    /// <summary>Instalação por jogo.</summary>
    public IReadOnlyList<(string Id, string Name, GameInstallStatus Status)> Games { get; init; } = [];

    /// <summary>Conectores que vieram com um manifesto que não vale.</summary>
    public IReadOnlyList<RefusedConnector> RefusedConnectors { get; init; } = [];

    /// <summary>Jogos conectados.</summary>
    public IReadOnlyList<DiagnosticSession> Sessions { get; init; } = [];

    /// <summary>A IA local.</summary>
    public required AiStatus Ai { get; init; }

    /// <summary>O microfone (nulo = não conferido).</summary>
    public AudioSourceStatus? Microphone { get; init; }

    /// <summary>A voz da companheira (nulo = não conferida).</summary>
    public CompanionVoiceStatus? Voice { get; init; }

    /// <summary>Espaço livre na unidade dos dados, em bytes (nulo = desconhecido).</summary>
    public long? FreeBytes { get; init; }

    /// <summary>VPNs de jogo ligadas (Radmin, Hamachi...).</summary>
    public IReadOnlyList<string> Vpns { get; init; } = [];

    /// <summary>O firewall do Windows tem regra bloqueando o bridge.</summary>
    public bool FirewallBlocks { get; init; }

    /// <summary>Amigos na sala: nome e atraso em ms.</summary>
    public IReadOnlyList<(string Name, uint RttMs, bool Ready)> Friends { get; init; } = [];
}

/// <summary>Transforma os fatos em itens (sem tocar no computador).</summary>
public static class DiagnosticChecks
{
    /// <summary>Protocolo deste ModBridge.</summary>
    public const uint ProtocolMinor = ConnectorReader.Protocol;

    private const long GiB = 1024L * 1024 * 1024;

    /// <summary>Sem isto, o jogo conecta mas o essencial falha.</summary>
    private static readonly string[] s_essential =
        ["player.query", "player.movement", "world.query", "npc.query", "companion.spawn", "companion.control", "perception.vision"];

    /// <summary>Confere tudo.</summary>
    public static IReadOnlyList<DiagnosticItem> Evaluate(DiagnosticFacts f)
    {
        var items = new List<DiagnosticItem>();
        Bridge(f, items);
        Games(f, items);
        Ai(f, items);
        Audio(f, items);
        Computer(f, items);
        Coop(f, items);
        return items;
    }

    private static void Bridge(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        const string group = "ModBridge";
        var running = f.Bridge is BridgeState.Running or BridgeState.Attached;
        items.Add((running, f.BridgeAnswers) switch
        {
            (true, true) => new("bridge", group, DiagnosticLevel.Ok, "Ponte com os jogos", "No ar e respondendo."),
            (true, false) => new("bridge", group, DiagnosticLevel.Error, "Ponte com os jogos", "Está aberta, mas não responde.", "restartBridge", "Reiniciar"),
            _ when f.Bridge == BridgeState.Starting => new("bridge", group, DiagnosticLevel.Warning, "Ponte com os jogos", "Ainda está iniciando. Confira de novo em alguns segundos."),
            _ => new("bridge", group, DiagnosticLevel.Error, "Ponte com os jogos",
                "Está parada. " + (string.IsNullOrWhiteSpace(f.BridgeError) ? "" : $"Motivo: {f.BridgeError}"), "restartBridge", "Reiniciar"),
        });
        items.Add(f.BusyPorts.Count == 0
            ? new("ports", group, DiagnosticLevel.Ok, "Portas", "Livres para o ModBridge.")
            : new("ports", group, DiagnosticLevel.Error, "Portas",
                $"Outro programa está usando a porta {string.Join(" e a ", f.BusyPorts)}. Feche-o (ou outro ModBridge aberto) e reinicie a ponte.",
                "restartBridge", "Reiniciar"));
    }

    private static void Games(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        const string group = "Jogos";
        foreach (var (id, name, status) in f.Games.Where(g => g.Status.State != InstallState.NotSupportedYet))
        {
            var connected = f.Sessions.Any(s => string.Equals(s.Game, id, StringComparison.OrdinalIgnoreCase));
            var one = status.Targets.Count == 1;
            items.Add(status.State switch
            {
                InstallState.Installed or InstallState.NotRequired => new($"game:{id}", group, DiagnosticLevel.Ok, name, status.Message),
                InstallState.NotDetected => new($"game:{id}", group, DiagnosticLevel.Info, name, status.Message),
                InstallState.Outdated => new($"game:{id}", group, DiagnosticLevel.Warning, name,
                    status.Message + (connected ? " Feche o jogo antes de atualizar." : ""),
                    one && !connected ? $"updateMod:{id}" : "open:games", one && !connected ? "Atualizar o mod" : "Abrir a tela Jogar"),
                InstallState.GameFound => new($"game:{id}", group, DiagnosticLevel.Warning, name, status.Message, "open:games", "Abrir a tela Jogar"),
                _ => new($"game:{id}", group, DiagnosticLevel.Error, name, status.Message, "open:games", "Abrir a tela Jogar"),
            });
            items.AddRange(status.Notes.Select(n => new DiagnosticItem(
                $"game:{id}:{n.Id}", group, n.Warning ? DiagnosticLevel.Warning : DiagnosticLevel.Info, n.Title, n.Text)));
        }

        items.AddRange(f.RefusedConnectors.Select(c => new DiagnosticItem($"connector:{c.Folder}", group, DiagnosticLevel.Error, $"Conector {c.Folder}", c.Reason)));
        if (f.Sessions.Count == 0)
        {
            items.Add(new("session", group, DiagnosticLevel.Info, "Conexão", "Nenhum jogo conectado agora. Abra o jogo e entre num mundo para conferir."));
        }

        foreach (var s in f.Sessions)
        {
            var name = GameStatusMonitor.DisplayNameFor(s.Game);
            var missing = s_essential.Where(c => !s.Capabilities.Contains(c)).ToList();
            var old = s.Major != 1 || s.Minor < ProtocolMinor;
            var ours = ModBridge.Installers.Connectors.Find(s.Game)?.Kind is "fabric" or "skse";
            items.Add(ours && s.Minor > ProtocolMinor
                ? new($"session:{s.Game}", group, DiagnosticLevel.Warning, $"{name} conectado",
                    $"O mod é mais novo que este ModBridge (protocolo {s.Major}.{s.Minor}). Atualize o ModBridge.")
                : ours && old
                    ? new($"session:{s.Game}", group, DiagnosticLevel.Warning, $"{name} conectado",
                        $"O mod aberto é antigo (protocolo {s.Major}.{s.Minor}; o atual é 1.{ProtocolMinor}). Feche o jogo e atualize o mod.", "open:games", "Abrir a tela Jogar")
                    : ours && missing.Count > 0
                        ? new($"session:{s.Game}", group, DiagnosticLevel.Warning, $"{name} conectado",
                            $"Falta no jogo agora: {string.Join(", ", missing)}. Se você está no menu, entre num mundo.")
                        : new($"session:{s.Game}", group, DiagnosticLevel.Ok, $"{name} conectado",
                            $"Versão {s.GameVersion}, protocolo {s.Major}.{s.Minor}."));
        }
    }

    private static void Ai(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        const string group = "IA";
        if (!f.Ai.Enabled)
        {
            items.Add(new("motor", group, DiagnosticLevel.Info, "motor-llm", "A IA está desligada nas configurações.", "open:ai", "Abrir IA e modelos"));
            return;
        }

        if (!f.Ai.Available)
        {
            items.Add(new("motor", group, DiagnosticLevel.Error, "motor-llm", "Está fechado: sem ele a companheira não pensa nem fala.", "startMotor", "Abrir o motor-llm"));
            return;
        }

        items.Add(new("motor", group, DiagnosticLevel.Ok, "motor-llm", $"Aberto, versão {f.Ai.MotorVersion}."));
        var model = f.Ai.Models.FirstOrDefault(m => m.IsDefault) ?? f.Ai.Models.FirstOrDefault(m => m.Name == f.Ai.DefaultModel);
        items.Add(model switch
        {
            null => new("model", group, DiagnosticLevel.Error, "Modelo", "Nenhum modelo padrão escolhido.", "open:ai", "Abrir IA e modelos"),
            { State: "Ausente" or "Desconhecida" } => new("model", group, DiagnosticLevel.Error, "Modelo", $"{model.Name} não foi baixado.", "open:ai", "Abrir IA e modelos"),
            { State: "Erro" } => new("model", group, DiagnosticLevel.Error, "Modelo", $"{model.Name} deu erro ao carregar.", "open:ai", "Abrir IA e modelos"),
            { State: "Carregando" } => new("model", group, DiagnosticLevel.Warning, "Modelo", $"{model.Name} está carregando."),
            { State: "NoDisco" } => new("model", group, DiagnosticLevel.Ok, "Modelo", $"{model.Name} baixado; carrega na primeira conversa."),
            _ => new("model", group, DiagnosticLevel.Ok, "Modelo", $"{model.Name} pronto."),
        });
        foreach (var gpu in f.Ai.Gpus)
        {
            var free = gpu.VramFree / (double)GiB;
            var text = string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{free:0.0} GB livres de {gpu.VramTotal / (double)GiB:0.0} GB.");
            items.Add(free < 1
                ? new($"gpu:{gpu.Index}", group, DiagnosticLevel.Warning, gpu.Name, text + " Está quase cheia: o jogo pode engasgar. Use um modelo menor.", "open:ai", "Abrir IA e modelos")
                : new($"gpu:{gpu.Index}", group, DiagnosticLevel.Ok, gpu.Name, text));
        }
    }

    private static void Audio(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        const string group = "Voz e microfone";
        if (f.Voice is { } v)
        {
            items.Add(v.State switch
            {
                CompanionVoiceState.Off => new("voice", group, DiagnosticLevel.Info, "Voz", "Desligada.", "open:audio", "Abrir Áudio"),
                CompanionVoiceState.Muted => new("voice", group, DiagnosticLevel.Info, "Voz", "Silenciada.", "open:audio", "Abrir Áudio"),
                CompanionVoiceState.Unavailable => new("voice", group, DiagnosticLevel.Error, "Voz", v.Reason, "open:audio", "Abrir Áudio"),
                _ => new("voice", group, DiagnosticLevel.Ok, "Voz", string.IsNullOrWhiteSpace(v.Voice) ? "Pronta." : $"{v.Voice}, pronta."),
            });
        }

        if (f.Microphone is { } m)
        {
            items.Add(m.State switch
            {
                AudioState.Off => new("microphone", group, DiagnosticLevel.Info, "Microfone", "Desligado.", "open:audio", "Abrir Áudio"),
                AudioState.Muted => new("microphone", group, DiagnosticLevel.Info, "Microfone", "Mudo.", "open:audio", "Abrir Áudio"),
                AudioState.Waiting => new("microphone", group, f.Sessions.Count > 0 ? DiagnosticLevel.Warning : DiagnosticLevel.Info, "Microfone",
                    string.IsNullOrWhiteSpace(m.Reason) ? "Ligado, esperando." : m.Reason, "open:audio", "Abrir Áudio"),
                _ => new("microphone", group, DiagnosticLevel.Ok, "Microfone", "Ouvindo."),
            });
        }
    }

    private static void Computer(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        if (f.FreeBytes is not { } free)
        {
            return;
        }

        var text = string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{free / (double)GiB:0.0} GB livres.");
        items.Add(new("disk", "Computador", free < GiB ? DiagnosticLevel.Error : free < 5 * GiB ? DiagnosticLevel.Warning : DiagnosticLevel.Ok,
            "Espaço em disco", free < 5 * GiB ? text + " Libere espaço: clipes, prints e modelos precisam dele." : text));
    }

    private static void Coop(DiagnosticFacts f, List<DiagnosticItem> items)
    {
        const string group = "Jogar com amigos";
        items.Add(f.Vpns.Count > 0
            ? new("vpn", group, DiagnosticLevel.Ok, "VPN", $"{string.Join(", ", f.Vpns)} ligada.")
            : new("vpn", group, DiagnosticLevel.Info, "VPN", "Nenhuma ligada. Para jogar com amigos de outra casa, ligue o Radmin VPN ou o Hamachi nos dois computadores."));
        items.Add(f.FirewallBlocks
            ? new("firewall", group, DiagnosticLevel.Warning, "Firewall", "O Windows bloqueia o ModBridge: libere o modbridge-bridge no Firewall do Windows, senão os amigos não entram.")
            : new("firewall", group, DiagnosticLevel.Ok, "Firewall", "Nenhum bloqueio ao ModBridge."));
        foreach (var (name, rtt, ready) in f.Friends)
        {
            items.Add(!ready
                ? new($"friend:{name}", group, DiagnosticLevel.Error, name, "Sem resposta.")
                : new($"friend:{name}", group, rtt > 150 ? DiagnosticLevel.Warning : DiagnosticLevel.Ok, name,
                    $"{rtt} ms de atraso." + (rtt > 150 ? " Acima de 150 ms os movimentos ficam atrasados." : "")));
        }
    }
}

/// <summary>Olha o computador (só leitura).</summary>
public static class DiagnosticProbe
{
    /// <summary>Portas locais do ModBridge.</summary>
    private static readonly int[] s_ports = [47800, 47900];

    /// <summary>Junta os fatos. Nunca lança por falha de uma checagem.</summary>
    public static async Task<DiagnosticFacts> CollectAsync(
        BridgeState bridge, string? controlAddress, string? bridgeError, AiStatus ai, AudioSourceStatus? microphone, CompanionVoiceStatus? voice,
        CancellationToken ct = default)
    {
        var running = bridge is BridgeState.Running or BridgeState.Attached;
        var sessions = running ? await SessionsAsync(controlAddress, ct).ConfigureAwait(false) : null;
        return await Task.Run(() => new DiagnosticFacts
        {
            Bridge = bridge,
            BridgeError = bridgeError,
            BridgeAnswers = sessions is not null,
            BusyPorts = running || bridge == BridgeState.Starting ? [] : s_ports.Where(Busy).ToList(),
            Games = GameInstallers.All.Select(i => (i.GameId, i.DisplayName, Detect(i))).ToList(),
            RefusedConnectors = Connectors.Refused,
            Sessions = sessions ?? [],
            Ai = ai,
            Microphone = microphone,
            Voice = voice,
            FreeBytes = FreeSpace(),
            Vpns = Vpns(),
            FirewallBlocks = FirewallBlocks(),
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<DiagnosticSession>?> SessionsAsync(string? address, CancellationToken ct)
    {
        try
        {
            await using var client = await ModBridgeClient.ConnectAsync(
                new ModBridgeClientOptions { Address = address, ConnectTimeout = TimeSpan.FromSeconds(3), DefaultCallTimeout = TimeSpan.FromSeconds(3) }, ct).ConfigureAwait(false);
            return (await client.ListSessionsAsync(ct).ConfigureAwait(false))
                .Select(s => new DiagnosticSession(
                    s.Game, s.GameVersion, s.ProtocolVersion?.Major ?? 0, s.ProtocolVersion?.Minor ?? 0, s.Capabilities.Select(c => c.Name).ToHashSet()))
                .ToList();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static GameInstallStatus Detect(IGameModInstaller installer)
    {
        try
        {
            return installer.Detect();
        }
        catch (Exception ex)
        {
            return new GameInstallStatus(InstallState.GameFound, $"Não foi possível conferir: {ex.Message}", [], null);
        }
    }

    private static bool Busy(int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    private static long? FreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(ModBridgeHome.Directory)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static List<string> Vpns()
    {
        try
        {
            string[] known = ["Radmin", "Hamachi", "ZeroTier", "Tailscale"];
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Select(n => known.FirstOrDefault(k => $"{n.Name} {n.Description}".Contains(k, StringComparison.OrdinalIgnoreCase)))
                .OfType<string>().Distinct().ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static bool FirewallBlocks() => OperatingSystem.IsWindows() && FirewallBlocksBridge();

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool FirewallBlocksBridge()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
            return key is not null && key.GetValueNames().Any(name => key.GetValue(name) is string rule &&
                rule.Contains("modbridge-bridge.exe", StringComparison.OrdinalIgnoreCase)
                && rule.Contains("|Action=Block|", StringComparison.OrdinalIgnoreCase)
                && rule.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase)
                && rule.Contains("|Dir=In|", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
