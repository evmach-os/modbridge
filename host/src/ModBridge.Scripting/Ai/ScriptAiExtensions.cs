// Extensões de IA para scripts: ctx.Llm() (o motor-llm cru), ctx.Ai(perfil) (a camada de IA para jogos) e
// ctx.AiMemory() (memória de eventos). A conexão com o motor é do processo (AiMotors): sobrevive ao hot reload e não
// guarda nada do script. O motor é opcional: sem ele, os pedidos lançam exceções com frase clara (ou use as variantes
// ...OrDefault... da camada de IA), e os cérebros usam o Fallback.

using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Atalhos do motor-llm para scripts.</summary>
public static class LlmScriptExtensions
{
    /// <summary>
    /// O motor-llm (conexão do processo, no endereço <c>ai.address</c> do projeto ou o padrão). Sem o app aberto, os
    /// pedidos lançam <see cref="LlmUnavailableException"/>.
    /// </summary>
    public static MotorLlmClient Llm(this ScriptContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return AiMotors.Get(ctx.AiEnvironment.Settings.Address);
    }

    /// <summary>Um quadro da captura (memória compartilhada) como imagem para o modelo — BGRA, sem copiar.</summary>
    /// <param name="frame">O quadro (<c>FrameReader.TryReadLatest</c>).</param>
    /// <param name="tokenBudget">0 = o padrão do pedido; 70 (rápido) · 140 · 280 (mais detalhe).</param>
    /// <exception cref="LlmMediaNotSupportedException">O quadro não está em BGRA8.</exception>
    public static LlmImage ToLlmImage(this Frame frame, int tokenBudget = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return frame.Format == FrameFormat.Bgra8
            ? LlmImage.FromBgra(frame.Data, frame.Width, frame.Height, frame.Stride, tokenBudget)
            : throw new LlmMediaNotSupportedException($"quadro em {frame.Format}: o motor recebe BGRA8 da captura.");
    }
}

/// <summary>A camada de IA para jogos nos scripts (perfis do manifesto, contexto do jogo, ferramentas, rastro).</summary>
public static class AiScriptExtensions
{
    /// <summary>
    /// Cliente de IA no perfil (nulo = o padrão do projeto), com o nome do script como origem no rastro. Ex.:
    /// <c>var texto = await ctx.Ai("visao").Prompt("O que há na tela?").WithScreen().AskAsync(ct);</c>
    /// </summary>
    /// <exception cref="AiException">Perfil desconhecido (a mensagem lista os perfis).</exception>
    public static AiClient Ai(this ScriptContext ctx, string? profile = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.AiEnvironment.For(profile, ctx.ScriptName);
    }

    /// <summary>
    /// Memória de eventos da sessão (o host guarda cada evento): <c>ctx.AiMemory().Note("O jogador pediu madeira.")</c>
    /// aparece nas "Notas" do contexto do jogo.
    /// </summary>
    public static EventMemory AiMemory(this ScriptContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.AiEnvironment.Memory;
    }
}
