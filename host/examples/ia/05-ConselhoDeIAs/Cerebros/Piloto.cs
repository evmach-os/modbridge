// Piloto — cérebro que decide a próxima ação do JOGADOR, por votação entre duas IAs locais.
//
// - Brain<Plano>: a decisão é tipada. O motor só deixa cada modelo escrever um JSON no esquema de Plano (os dois
//   campos são enums = listas de opções), e ActAsync recebe o objeto pronto.
// - Vote("visao", "rapido"): o mesmo pedido (contexto montado UMA vez) vai aos dois perfis em paralelo; vence a
//   maioria (empate = a ordem da lista, ou seja, "visao"). Os votos são comparados pelo JSON inteiro: por isso o
//   Plano só tem campos de opções — um texto livre ("motivo") quase nunca sairia igual de dois modelos, e todo voto
//   viraria empate. Cada voto fica no rastro (painel IA → Chamadas); consultar-conselho mostra a votação no log.
// - DryRun = true: começa "só registrando" — decide e registra, mas não mexe no jogador. A ação assumir-controle
//   liga de verdade (ctx.Brains.SetDryRun("piloto", false)); soltar-controle volta a só registrar.
// - Sem print aqui: o rapido (Qwen3.5-0.8B) não enxerga imagem. Com p.Screen(), o voto dele cairia na reserva
//   do perfil ("visao") e os dois votos viriam do mesmo modelo.
// - ShouldWake: o WakeOn entity.damaged vale só para dano no próprio jogador (sem o filtro, qualquer bicho levando
//   dano por perto interromperia a votação — visto no jogo, com chuva e lulas).
// - Sem o motor-llm, Fallback: se algo levou dano, para o jogador por segurança; no resto, não faz nada.

[Brain("piloto", EveryMs = 4000, WakeOn = ["entity.damaged"], DryRun = true,
    Description = "Decide a próxima ação do jogador por votação entre os perfis visao e rapido.")]
public sealed class Piloto : Brain<Piloto.Plano>
{
    /// <summary>As instruções do piloto (também usadas pela ação consultar-conselho).</summary>
    public const string Rules =
        "Você pilota o jogador num jogo. Escolha UMA ação — Andar, Pular, Olhar, Parar ou Esperar — e uma direção "
        + "(para Andar: para onde ir; para Olhar: para onde virar; nas outras, Frente). Evite perigos e explore com calma.";

    /// <summary>As ações possíveis (o modelo escolhe uma).</summary>
    public enum Acao
    {
        Andar,
        Pular,
        Olhar,
        Parar,
        Esperar,
    }

    /// <summary>A direção de Andar e de Olhar.</summary>
    public enum Direcao
    {
        Frente,
        Tras,
        Esquerda,
        Direita,
    }

    /// <summary>A decisão. Os nomes viram o JSON que o modelo escreve: {"acao": "Andar", "direcao": "Frente"}.</summary>
    public sealed record Plano(Acao Acao, Direcao Direcao);

    protected override string SystemPrompt => Rules;

    private string? _playerId;

    // Avisa que começa só registrando e guarda quem é o jogador, para o filtro de eventos abaixo.
    protected override async Task OnStartAsync(ScriptContext ctx, CancellationToken ct)
    {
        ctx.Log.Info("piloto ligado só registrando (DryRun): rode a ação assumir-controle para ele mexer no jogador.");
        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            try
            {
                _playerId = (await ctx.Session.Player.GetLocalAsync(ct)).Ref.Id;
            }
            catch (ModBridgeException)
            {
                // sem jogador local (ex.: servidor): acorda com qualquer dano
            }
        }
    }

    // WakeOn = entity.damaged acorda com o dano de QUALQUER entidade (uma lula na chuva, um peixe...). Só o dano no
    // jogador interessa: o resto nem interrompe a votação em andamento.
    protected override bool ShouldWake(ScriptContext ctx, GameEvent e) =>
        _playerId is null || e.SourceId == _playerId; // entity.damaged: source = quem foi atingido

    // Sem jogador na sessão não há o que pilotar: o ciclo é pulado.
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery);

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var hurt = cycle.Trigger.Event is { } e && e.Is(EventTypes.EntityDamaged);
        var question = hurt
            ? "Alguém levou dano por perto (veja os últimos eventos). Qual a próxima ação?"
            : "Qual a próxima ação do jogador?";

        // contexto + prompt + votação entre dois perfis.
        p.Context(GameContext.Player | GameContext.World | GameContext.Nearby | GameContext.RecentEvents)
            .Prompt(question)
            .Vote("visao", "rapido");
    }

    protected override async Task ActAsync(Plano plan, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        ctx.Log.Info($"piloto: {plan.Acao} ({plan.Direcao}).");
        var caps = ctx.Session.Capabilities;
        var player = ctx.Session.Player;
        try
        {
            // O lado de cada sinal (strafe, giro) segue a convenção do jogo: troque aqui se vier invertido.
            switch (plan.Acao)
            {
                case Acao.Andar when caps.Has(CapabilityNames.PlayerMovement):
                {
                    var (forward, strafe) = plan.Direcao switch
                    {
                        Direcao.Tras => (-1f, 0f),
                        Direcao.Esquerda => (0f, -1f),
                        Direcao.Direita => (0f, 1f),
                        _ => (1f, 0f),
                    };
                    await player.SetMovementAsync(forward, strafe, duration: TimeSpan.FromSeconds(1.5), ct: ct);
                    break;
                }

                case Acao.Pular when caps.Has(CapabilityNames.PlayerJump):
                    await player.JumpAsync(ct: ct);
                    break;

                case Acao.Olhar when caps.Has(CapabilityNames.PlayerLook) && plan.Direcao != Direcao.Frente:
                {
                    var degrees = plan.Direcao switch
                    {
                        Direcao.Esquerda => -45f,
                        Direcao.Direita => 45f,
                        _ => 180f,
                    };
                    await player.TurnAsync(degrees, ct: ct);
                    break;
                }

                case Acao.Parar when caps.Has(CapabilityNames.PlayerMovement):
                    await player.StopAsync(ct: ct);
                    break;

                default:
                    break; // Esperar (ou sem a capacidade): nada neste ciclo.
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o piloto não conseguiu agir: {ex.Message}");
        }
    }

    // Sem IA: depois de um dano, para por segurança; no resto, nulo = não age.
    protected override Plano? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) =>
        cycle.Trigger.Event is { } e && e.Is(EventTypes.EntityDamaged) ? new Plano(Acao.Parar, Direcao.Frente) : null;

    protected override async Task OnStopAsync(ScriptContext ctx)
    {
        // Ao parar, solta as teclas (se estava andando, o jogador não sai sozinho).
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.StopAsync(ct: ctx.CancellationToken);
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
    }
}
