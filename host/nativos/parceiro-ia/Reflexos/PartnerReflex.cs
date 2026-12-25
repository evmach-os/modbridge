// PartnerReflex — o REFLEXO de combate do parceiro ("parceiro-combate"): o cérebro rápido que reage ao perigo em
// milissegundos e APRENDE com o que acontece depois.
//
// Três níveis trabalham juntos (docs/propostas/APRENDIZADO-3-NIVEIS.md):
// 1. este reflexo, a cada 150 ms, com ou sem IA: olha a situação (a ameaça mais perto, a vida dele e a do dono, a mão,
//    o escudo, água, buraco, noite...) e escolhe na hora uma ação — atacar, fugir, recuar, pular de lado, ir para a
//    água, bloquear, arco ou nada — pelos PESOS que aprendeu;
// 2. o "Escolher" do motor-llm (r.Choose abaixo): quando a situação muda de verdade (ameaça nova, o dono apanhando, a
//    vida caiu de faixa), o mesmo modelo do cérebro principal escolhe a tática dos próximos segundos, sem falar nada;
//    o reflexo também aprende OBSERVANDO essas escolhas — e continua sabendo quando o motor está fechado;
// 3. o cérebro principal (Cerebros/PartnerMind.cs) conversa e planeja. Enquanto este reflexo age, o principal e as
//    tarefas esperam (Partner.ReflexHolds: ctx.Reflexes.IsActive + 3 s de calma) e depois retomam o que faziam.
//
// O que é bom ou ruim (os IMPACTOS) vem pronto do pacote do Minecraft: levar dano (−1 por coração), o dono levar dano
// (−2 por coração), bater num hostil (+), matar um hostil (+3), bater num enderman/lobo/golem (−1), desligar (−10), o
// dono morrer (−15)... Cada impacto vai para as decisões dos segundos anteriores — mais para a que mirou a mesma
// entidade (crédito causal: levar o golpe do enderman 8 s depois de bater nele ensina "não bata no enderman").
//
// Tudo o que está aqui é o PADRÃO; o painel "Aprendizado" do Studio mostra os pesos ao vivo e deixa mudar impactos,
// bom senso e travas sem mexer no código (fica no manifesto, seção "learning").
//
// Opções (painel "Opções"): "reflexos" (liga/desliga este reflexo, padrão sim) e "treinoReflexos" (modo treino:
// experimenta mais para aprender mais rápido, nunca em perigo crítico; padrão não).

using ModBridge.Scripting.Minecraft;

[Reflex(Partner.ReflexName)]
public sealed class PartnerReflex : MinecraftCompanionReflex
{
    /// <summary>
    /// Quem é o parceiro: o que este nativo chamou (Partner.CompanionId). Desligado (vida em 0) ou ainda sem parceiro,
    /// nulo — aí a percepção não lê nada e o reflexo não age.
    /// </summary>
    protected override Func<ScriptContext, string?>? CompanionSelector =>
        _ => Partner.PoweredOff ? null : Partner.CompanionId;

    /// <summary>Quem é o dono: o jogador que chamou o parceiro.</summary>
    protected override Func<ScriptContext, string?>? OwnerSelector => _ => Partner.OwnerId;

    protected override void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
    {
        // Ligado e modo treino: o que o jogador escolheu nas Opções (as chaves estão em PartnerOptions.cs).
        r.Enabled(ctx.Options.Get(PartnerOptions.ReflexesKey, true));
        r.Training(ctx.Options.Get(PartnerOptions.ReflexTrainingKey, false));

        // Quem age é o parceiro atual do dono (o mesmo que a percepção olha).
        r.Subject(_ => Partner.PoweredOff ? null : Partner.CompanionId);

        // As frases do que ele aprendeu ("Aprendi: contra creeper perto, recuar costuma dar certo") vão para a memória
        // global do MESMO personagem que o cérebro principal usa — assim a IA conta o que aprendeu na conversa.
        r.Character(Partner.MemoryName);

        // Nível 2: o motor escolhe a tática quando a situação muda, com o modelo e a sessão do cérebro principal
        // (PartnerMind.BrainName). Sem motor (fechado, ocupado, atrasado), só o reflexo decide.
        r.Choose(c => c
            .Motor(sessionOfBrain: PartnerMind.BrainName)
            .Role("Você é o parceiro robô do jogador no Minecraft; escolha a melhor reação."));
    }
}
