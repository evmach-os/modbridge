using System.Windows;
using ModBridge.Mcp;

namespace ModBridge.Studio;

/// <summary>
/// Modo <c>ModBridge.exe mcp --project "&lt;pasta&gt;"</c> (servidor MCP para Claude Code, Copilot, Cursor, Gemini, Codex,
/// Grok...). O <c>ModBridge.exe</c> é um app WPF (subsistema GUI), mas o cliente MCP o abre com stdin/stdout/stderr
/// redirecionados para pipes: os handles padrão existem mesmo sem console, e o servidor lê e escreve neles direto (sem
/// AttachConsole, sem janela de console). Nada do app normal é criado: nem a janela, nem o WebView2, nem a bandeja, nem o
/// bridge supervisionado, e a instância única fica de fora (cada ferramenta abre o seu processo, que convive com o Studio
/// aberto). O WPF só mantém o processo vivo (<c>ShutdownMode="OnExplicitShutdown"</c>) até o cliente fechar o stdin.
/// </summary>
public partial class App
{
    private void StartMcpServer(string[] args)
    {
        _ = Task.Run(async () =>
        {
            int code;
            try
            {
                code = await McpProgram.RunAsync(args).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("servidor MCP", ex);
                code = 1;
            }

            try
            {
                await Dispatcher.InvokeAsync(() => Shutdown(code));
            }
            catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
            {
                // O app já está saindo (logoff/desligamento).
            }
        });
    }
}
