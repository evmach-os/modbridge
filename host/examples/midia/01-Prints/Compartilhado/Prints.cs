// Prints — configuração e estado compartilhado do projeto.
//
// Tudo no projeto compila junto: o principal (Principal/PeriodicPrints.cs), o handler de morte
// (Eventos/entity.died/PrintOnDeath.cs) e a ação "tirar-print" (Acoes/Assincronas/TakePrint.cs) enxergam esta classe.
//
// Ajuste aqui:
// - WindowTitle: vazio = a janela do jogo da sessão. Para um jogo sem shim, ponha parte do título da janela
//   (com o bridge em --mock, a sessão mock-1 serve só de "âncora" para o projeto rodar);
// - Interval: de quanto em quanto tempo sai o print periódico;
// - KeepLatest: quantos prints DESTE projeto ficam no disco (os mais antigos são apagados).
//
// Campos estáticos valem para a versão carregada (zeram a cada hot reload); a lista de prints fica no ctx.State da
// ação, que sobrevive ao hot reload e, salvo em .state/, a reinícios.

public static class Prints
{
    public const string WindowTitle = "";
    public const int KeepLatest = 20;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(30);

    private static readonly object Sync = new();
    private static DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
    private static bool _warnedMissing;

    /// <summary>Os prints estão pausados depois de uma falha (ex.: a janela sumiu)?</summary>
    public static bool IsPaused
    {
        get
        {
            lock (Sync)
            {
                return DateTimeOffset.UtcNow < _pausedUntil;
            }
        }
    }

    /// <summary>Pausa os prints por <see cref="PauseAfterFailure"/> (para não encher o log de avisos).</summary>
    public static void PauseAfterError()
    {
        lock (Sync)
        {
            _pausedUntil = DateTimeOffset.UtcNow + PauseAfterFailure;
        }
    }

    /// <summary>
    /// O bridge tem <c>media.screen</c>? (A sessão traz as capacidades do jogo + as do bridge.) Sem ela — bridge com
    /// --no-media, por exemplo — avisa uma vez e o projeto segue sem prints.
    /// </summary>
    public static bool CanCapture(ScriptContext ctx)
    {
        if (ctx.Session.Capabilities.Has(MediaCapabilities.Screen))
        {
            return true;
        }

        lock (Sync)
        {
            if (_warnedMissing)
            {
                return false;
            }

            _warnedMissing = true;
        }

        ctx.Log.Warn("o bridge não tem media.screen (rodando com --no-media?): o projeto segue, mas sem prints.");
        return false;
    }

    /// <summary>Alvo do print: a janela do jogo da sessão, ou a janela de <see cref="WindowTitle"/>.</summary>
    public static ScreenshotOptions Options(ScriptContext ctx)
    {
        // Só o arquivo: os bytes (IncludeData) não são usados aqui, então não trafegam.
        var options = new ScreenshotOptions { IncludeData = false, SaveFile = true };
        return string.IsNullOrWhiteSpace(WindowTitle)
            ? options with { Session = ctx.Session.Id }
            : options with { WindowTitle = WindowTitle };
    }

    /// <summary>Texto do alvo para o log.</summary>
    public static string Describe(ScriptContext ctx) =>
        string.IsNullOrWhiteSpace(WindowTitle)
            ? $"a janela do jogo da sessão {ctx.Session.Id}"
            : $"a janela \"{WindowTitle}\"";

    /// <summary>Pede um print à ação "tirar-print" (fila: um print por vez), se der.</summary>
    public static void Request(ScriptContext ctx, string reason)
    {
        if (!CanCapture(ctx) || IsPaused)
        {
            return;
        }

        ctx.Actions.Run("tirar-print", ActionArgs.Of(("motivo", reason)));
    }
}
