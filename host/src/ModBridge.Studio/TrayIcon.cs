using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using ModBridge.Runtime;
using ModBridge.Studio.Services;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace ModBridge.Studio;

/// <summary>Ações do menu da bandeja (implementadas por <see cref="App"/>; chamadas na thread da UI).</summary>
internal interface ITrayHost
{
    void ShowStudio();

    void OpenActiveProjectInStudio();

    void RunActiveProject();

    void StopActiveProject();

    void SetStartWithWindows(bool enabled);

    void Exit();

    /// <summary>Abre o Studio no diálogo "IA e modelos".</summary>
    void OpenAiDialog();

    /// <summary>Abre o Studio na tela Áudio.</summary>
    void OpenAudioDialog();

    /// <summary>Abre o Studio no diagnóstico.</summary>
    void OpenDiagnostics();

    /// <summary>Abre o motor-llm (caminho conhecido) e avisa o resultado.</summary>
    void StartMotor();
}

/// <summary>Estado mostrado pelo ícone da bandeja (CONTRACTS §8.5).</summary>
internal enum TrayVisual
{
    /// <summary>Cinza: bridge parado/iniciando.</summary>
    Stopped,

    /// <summary>Vermelho: o bridge falhou ou caiu.</summary>
    Error,

    /// <summary>Azul: bridge ok, nenhum jogo conectado.</summary>
    Ready,

    /// <summary>Verde: jogo conectado.</summary>
    Connected,

    /// <summary>Verde com ponto: scripts rodando.</summary>
    ScriptsRunning,

    /// <summary>Laranja com um microfone: o microfone está aberto (vem antes dos estados do jogo).</summary>
    Microphone,
}

/// <summary>
/// Ícone na bandeja (WinForms <see cref="WinForms.NotifyIcon"/> dentro do app WPF): ícone por estado (o do app + um
/// selo colorido desenhado em tempo de execução), dica com uma linha por jogo (e a da IA local), notificações de jogo
/// conectado/desconectado e o menu (Abrir Studio · Projeto ativo · IA · Iniciar com o Windows · Sair).
/// Tudo na thread da UI.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>Limite do Windows para a dica do ícone (NOTIFYICONDATA.szTip, sem o terminador).</summary>
    private const int MaxTooltip = 127;

    private const string IconResource = "ModBridge.Studio.Assets.modbridge.ico";

    private readonly ITrayHost _host;
    private readonly RuntimeService _runtime;
    private readonly AiService _ai;
    private readonly AudioStudioService _audio;
    private readonly WinForms.NotifyIcon _notify;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Drawing.Font _boldFont;
    private readonly Drawing.Icon? _baseIcon;
    private readonly Dictionary<TrayVisual, Drawing.Icon> _icons = new();
    private readonly List<IntPtr> _ownedHandles = new();
    private TrayVisual? _visual;
    private string _tooltip = string.Empty;
    private bool _disposed;

    public TrayIcon(ITrayHost host, RuntimeService runtime, AiService ai, AudioStudioService audio)
    {
        _host = host;
        _runtime = runtime;
        _ai = ai;
        _audio = audio;
        _baseIcon = LoadBaseIcon();
        _menu = new WinForms.ContextMenuStrip();
        _boldFont = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold);
        _menu.Opening += OnMenuOpening;
        BuildMenu();

        _notify = new WinForms.NotifyIcon
        {
            ContextMenuStrip = _menu,
            Text = "ModBridge",
        };
        _notify.MouseClick += OnMouseClick;
        _notify.BalloonTipClicked += (_, _) => _host.ShowStudio();
        Refresh();
        _notify.Visible = true;
    }

    /// <summary>Atualiza ícone e dica (chamar na thread da UI quando o runtime avisar).</summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var visual = ComputeVisual();
        if (_visual != visual)
        {
            _visual = visual;
            _notify.Icon = IconFor(visual);
        }

        var tooltip = BuildTooltip();
        if (!string.Equals(tooltip, _tooltip, StringComparison.Ordinal))
        {
            _tooltip = tooltip;
            try
            {
                _notify.Text = tooltip;
            }
            catch (ArgumentOutOfRangeException)
            {
                // Limite menor numa versão antiga do WinForms: corta mais.
                _notify.Text = tooltip.Length > 63 ? tooltip[..62] + "…" : tooltip;
            }
        }
    }

    /// <summary>Notificação de jogo conectado/desconectado (se a opção estiver ligada).</summary>
    public void NotifyGame(GameStatus status, bool connected, bool enabled)
    {
        if (!enabled)
        {
            return;
        }

        if (connected)
        {
            var runtime = _runtime.GetStatus();
            var text = status.Summary;
            if (runtime.ActiveProjectName is { } name && runtime.AgentState is not ("off" or "paused"))
            {
                text += $"{Environment.NewLine}Projeto ativo: {name}";
            }

            ShowNotification("Jogo conectado", text);
        }
        else
        {
            ShowNotification("Jogo desconectado", $"{status.DisplayName}: a sessão foi encerrada.");
        }
    }

    /// <summary>Balão/toast do ícone.</summary>
    public void ShowNotification(string title, string text, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notify.ShowBalloonTip(
                5000,
                string.IsNullOrWhiteSpace(title) ? "ModBridge" : title,
                string.IsNullOrWhiteSpace(text) ? " " : text,
                icon);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException)
        {
            StudioDiagnostics.Write("notificação da bandeja", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _notify.Visible = false;
            _notify.Dispose();
            _menu.Dispose();
            _boldFont.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException or Win32Exception)
        {
            StudioDiagnostics.Write("remover o ícone da bandeja", ex);
        }

        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
        foreach (var handle in _ownedHandles)
        {
            DestroyIcon(handle);
        }

        _ownedHandles.Clear();
        _baseIcon?.Dispose();
    }

    // ------------------------------------------------------------------ estado

    private TrayVisual ComputeVisual()
    {
        switch (_runtime.BridgeState)
        {
            case BridgeState.Failed:
            case BridgeState.Crashed:
                return TrayVisual.Error;
            case BridgeState.Running:
            case BridgeState.Attached:
                break;
            default:
                return TrayVisual.Stopped;
        }

        if (_audio.Listening.MicrophoneOpen)
        {
            return TrayVisual.Microphone;
        }

        var games = _runtime.Games;
        if (games.Any(g => g.ScriptsRunning))
        {
            return TrayVisual.ScriptsRunning;
        }

        return games.Any(g => g.Connected) ? TrayVisual.Connected : TrayVisual.Ready;
    }

    /// <summary>
    /// Uma linha por jogo (<see cref="GameStatus.Summary"/>), melhor estado primeiro, e a da IA local
    /// (<see cref="AiStatus.Summary"/>, se ligada), até 127 caracteres.
    /// </summary>
    private string BuildTooltip()
    {
        var lines = new List<string>();
        if (_audio.Listening.MicrophoneOpen)
        {
            lines.Add("Microfone ligado: ouvindo");
        }

        var state = _runtime.BridgeState;
        if (state is not (BridgeState.Running or BridgeState.Attached))
        {
            lines.Add("ModBridge: " + BridgeLabel(state));
        }

        foreach (var game in _runtime.Games
                     .Where(g => g.Connected || g.ModInstalled || !_runtime.IsComingSoon(g.GameId))
                     .OrderByDescending(g => g.State)
                     .ThenBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            lines.Add(game.Summary);
        }

        if (lines.Count == 0)
        {
            lines.Add("ModBridge: nenhum jogo conectado");
        }

        if (_ai.Enabled)
        {
            // Sem espaço para tudo, a linha da IA fica no lugar da última linha de jogo (ela é uma só).
            var ai = _ai.Status.Summary;
            var withAi = new List<string>(lines) { ai };
            while (withAi.Count > 2 && string.Join("\n", withAi).Length > MaxTooltip)
            {
                withAi.RemoveAt(withAi.Count - 2);
            }

            return FitTooltip(withAi);
        }

        return FitTooltip(lines);
    }

    internal static string FitTooltip(IReadOnlyList<string> lines)
    {
        var text = string.Empty;
        foreach (var raw in lines)
        {
            var line = (raw ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (text.Length == 0)
            {
                text = line.Length > MaxTooltip ? line[..(MaxTooltip - 1)] + "…" : line;
                continue;
            }

            if (text.Length + 1 + line.Length > MaxTooltip)
            {
                break;
            }

            text += "\n" + line;
        }

        return text.Length == 0 ? "ModBridge" : text;
    }

    private static string BridgeLabel(BridgeState state) => state switch
    {
        BridgeState.Starting => "iniciando o bridge…",
        BridgeState.Running => "bridge rodando",
        BridgeState.Attached => "usando um bridge já aberto",
        BridgeState.Crashed => "o bridge caiu (reiniciando)",
        BridgeState.Failed => "o bridge falhou (abra o Studio)",
        _ => "bridge parado",
    };

    private static string AgentLabel(RuntimeStatusLike status) => status.AgentState switch
    {
        "running" => status.AgentSessionId is { } session ? $"Rodando na sessão {session}" : "Rodando",
        "waitingForGame" => "Esperando um jogo conectar",
        "waitingForBridge" => "Esperando o bridge",
        "error" => "Com erro (tentando de novo; veja o Studio)",
        "paused" => "Pausado (o Studio está executando um projeto)",
        "idle" => "Iniciando",
        _ => status.AutoRun ? "Parado" : "Parado (rodar automaticamente desligado)",
    };

    // ------------------------------------------------------------------ menu

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        BuildMenu();
        e.Cancel = false;
    }

    private void OnMouseClick(object? sender, WinForms.MouseEventArgs e)
    {
        if (e.Button == WinForms.MouseButtons.Left)
        {
            _host.ShowStudio();
        }
    }

    private void BuildMenu()
    {
        var old = _menu.Items.Cast<WinForms.ToolStripItem>().ToArray();
        _menu.Items.Clear();
        foreach (var item in old)
        {
            item.Dispose();
        }

        var dto = _runtime.GetStatus();
        var status = new RuntimeStatusLike(dto.AgentState, dto.AgentSessionId, dto.AutoRun);

        var open = new WinForms.ToolStripMenuItem("Abrir o ModBridge", null, (_, _) => _host.ShowStudio()) { Font = _boldFont };

        WinForms.ToolStripMenuItem project;
        if (dto.ActiveProject is null)
        {
            project = new WinForms.ToolStripMenuItem("Projeto ativo: nenhum") { Enabled = false };
        }
        else
        {
            var agentActive = dto.AgentState is not ("off" or "paused");
            var manualOnActive = dto.ManualRun && dto.ManualRunProject is not null
                                 && PathUtil.SamePath(dto.ManualRunProject, dto.ActiveProject);
            project = new WinForms.ToolStripMenuItem($"Projeto ativo: {dto.ActiveProjectName ?? dto.ActiveProject}");
            var state = new WinForms.ToolStripMenuItem(manualOnActive ? "Rodando pelo Studio (F5)" : AgentLabel(status)) { Enabled = false };
            var run = new WinForms.ToolStripMenuItem("Executar", null, (_, _) => _host.RunActiveProject())
            {
                Enabled = !agentActive && !dto.ManualRun,
            };
            var stop = new WinForms.ToolStripMenuItem("Parar", null, (_, _) => _host.StopActiveProject())
            {
                Enabled = agentActive || manualOnActive,
            };
            var openProject = new WinForms.ToolStripMenuItem("Abrir no Studio", null, (_, _) => _host.OpenActiveProjectInStudio());
            project.DropDownItems.AddRange(new WinForms.ToolStripItem[]
            {
                state,
                new WinForms.ToolStripSeparator(),
                run,
                stop,
                new WinForms.ToolStripSeparator(),
                openProject,
            });
        }

        var ai = BuildAiMenu();
        var microphone = _audio.Listening.Settings.Microphone;
        var audio = microphone.Enabled
            ? new WinForms.ToolStripMenuItem("Silenciar o microfone", null, (_, _) => _audio.SetMicrophoneMuted(!microphone.Muted)) { Checked = microphone.Muted }
            : new WinForms.ToolStripMenuItem("Áudio: microfone desligado…", null, (_, _) => _host.OpenAudioDialog());

        var companion = _audio.Listening.Settings.Companion;

        var startWithWindows = dto.StartWithWindows;
        var autostart = new WinForms.ToolStripMenuItem(
            "Iniciar com o Windows",
            null,
            (_, _) => _host.SetStartWithWindows(!startWithWindows))
        {
            Checked = startWithWindows,
        };
        var exit = new WinForms.ToolStripMenuItem("Sair", null, (_, _) => _host.Exit());

        _menu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            open,
            new WinForms.ToolStripSeparator(),
            project,
            new WinForms.ToolStripSeparator(),
        });
        _menu.Items.AddRange(ai);
        _menu.Items.Add(audio);
        if (companion.Enabled)
        {
            _menu.Items.Add(new WinForms.ToolStripMenuItem("Silenciar a voz do personagem", null, (_, _) => _audio.SetVoiceMuted(!companion.Muted)) { Checked = companion.Muted });
        }

        _menu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            new WinForms.ToolStripSeparator(),
            new WinForms.ToolStripMenuItem("Diagnóstico…", null, (_, _) => _host.OpenDiagnostics()),
            autostart,
            new WinForms.ToolStripSeparator(),
            exit,
        });
    }

    /// <summary>
    /// "IA: …" (resumo; abre o diálogo "IA e modelos") e, com o motor fechado e o caminho conhecido, "Abrir motor-llm".
    /// </summary>
    private WinForms.ToolStripItem[] BuildAiMenu()
    {
        var status = _ai.GetStatus();
        // "…" no fim: abre um diálogo. Resumo longo (nome de modelo grande) é cortado.
        var label = status.Summary.Length > 64 ? status.Summary[..63] + "…" : status.Summary + "…";
        var items = new List<WinForms.ToolStripItem>
        {
            new WinForms.ToolStripMenuItem(label.Replace("&", "&&"), null, (_, _) => _host.OpenAiDialog())
            {
                ToolTipText = "Abre o diálogo \"IA e modelos\" no Studio.",
            },
        };

        if (status.Enabled && status.CanStartMotor)
        {
            items.Add(new WinForms.ToolStripMenuItem("Abrir motor-llm", null, (_, _) => _host.StartMotor())
            {
                ToolTipText = status.MotorPath,
            });
        }

        return items.ToArray();
    }

    // ------------------------------------------------------------------ ícones

    private static Drawing.Icon? LoadBaseIcon()
    {
        try
        {
            using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream(IconResource);
            if (stream is null)
            {
                return null;
            }

            var size = WinForms.SystemInformation.SmallIconSize;
            return new Drawing.Icon(stream, size.Width >= 16 ? size : new Drawing.Size(16, 16));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or Win32Exception or ExternalException)
        {
            StudioDiagnostics.Write("ícone da bandeja", ex);
            return null;
        }
    }

    private Drawing.Icon IconFor(TrayVisual visual)
    {
        if (_icons.TryGetValue(visual, out var cached))
        {
            return cached;
        }

        var icon = Render(visual);
        _icons[visual] = icon;
        return icon;
    }

    /// <summary>Ícone do app + selo de estado no canto inferior direito.</summary>
    private Drawing.Icon Render(TrayVisual visual)
    {
        var size = Math.Max(16, WinForms.SystemInformation.SmallIconSize.Width);
        using var bitmap = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(Drawing.Color.Transparent);
            g.DrawIcon(_baseIcon ?? Drawing.SystemIcons.Application, new Drawing.Rectangle(0, 0, size, size));

            var color = visual switch
            {
                TrayVisual.Error => Drawing.Color.FromArgb(0xE5, 0x39, 0x35),
                TrayVisual.Ready => Drawing.Color.FromArgb(0x1E, 0x88, 0xE5),
                TrayVisual.Microphone => Drawing.Color.FromArgb(0xE6, 0x51, 0x00),
                TrayVisual.Connected or TrayVisual.ScriptsRunning => Drawing.Color.FromArgb(0x2E, 0xA0, 0x43),
                _ => Drawing.Color.FromArgb(0x8A, 0x8A, 0x8A),
            };

            var d = Math.Max(7f, size * 0.56f);
            var outer = new Drawing.RectangleF(size - d, size - d, d, d);
            using (var ring = new Drawing.SolidBrush(Drawing.Color.White))
            {
                g.FillEllipse(ring, outer);
            }

            var inset = Math.Max(1f, size / 16f);
            var inner = Drawing.RectangleF.Inflate(outer, -inset, -inset);
            using (var fill = new Drawing.SolidBrush(color))
            {
                g.FillEllipse(fill, inner);
            }

            if (visual == TrayVisual.Microphone)
            {
                // Cápsula e haste do microfone.
                var w = inner.Width * 0.3f;
                var x = inner.X + ((inner.Width - w) / 2f);
                using var white = new Drawing.SolidBrush(Drawing.Color.White);
                g.FillEllipse(white, x, inner.Y + (inner.Height * 0.16f), w, inner.Height * 0.48f);
                g.FillRectangle(white, x + (w * 0.35f), inner.Y + (inner.Height * 0.6f), w * 0.3f, inner.Height * 0.24f);
            }

            if (visual == TrayVisual.ScriptsRunning)
            {
                var dot = inner.Width * 0.42f;
                var center = new Drawing.RectangleF(
                    inner.X + ((inner.Width - dot) / 2f),
                    inner.Y + ((inner.Height - dot) / 2f),
                    dot,
                    dot);
                using var white = new Drawing.SolidBrush(Drawing.Color.White);
                g.FillEllipse(white, center);
            }
        }

        var handle = bitmap.GetHicon();
        _ownedHandles.Add(handle);
        return Drawing.Icon.FromHandle(handle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>O que o texto do agente precisa do status.</summary>
    private readonly record struct RuntimeStatusLike(string AgentState, string? AgentSessionId, bool AutoRun);
}
