// PartnerReflex — o REFLEXO de combate do parceiro ("parceiro-combate"): o cérebro rápido que reage ao perigo em
// milissegundos e APRENDE com o que acontece depois. Esta versão é SEM IA: só o reflexo decide (não há o "Escolher"
// do motor-llm) — e é por isso que ele é o que mais importa aqui.
//
// Como funciona (docs/propostas/APRENDIZADO-3-NIVEIS.md):
// - a cada 150 ms ele olha a situação — a ameaça mais perto (tipo, distância, se está atrás, em quem mira, creeper
//   chiando...), a vida dele e a do dono, a mão, o escudo, água, buraco, noite — e escolhe na hora uma ação: atacar,
//   fugir, recuar, pular de lado, ir para a água, bloquear, arco ou nada;
// - cada ação tem uma NOTA = a soma dos pesos das características da situação (ex.: "ameaca_tipo=creeper" pesa a favor
//   de recuar). Começa pelo bom senso do pacote do Minecraft e vai ajustando com a experiência;
// - o que é bom ou ruim (os IMPACTOS) vem pronto: levar dano (−1 por coração), o dono levar dano (−2 por coração),
//   bater num hostil (+), matar um hostil (+3), bater num enderman/lobo/golem (−1), desligar (−10), o dono morrer
//   (−15)... Cada impacto vai para as decisões dos segundos anteriores — mais para a que mirou a mesma entidade;
// - enquanto ele age, o Principal e as tarefas esperam (Partner.ReflexHolds: ctx.Reflexes.IsActive + 3 s de calma) e
//   depois retomam o que faziam.
//
// O painel "Aprendizado" do Studio mostra os pesos ao vivo e deixa mudar impactos, bom senso e travas sem mexer no
// código (fica no manifesto, seção "learning").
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

        // As frases do que ele aprendeu vão para a memória global do mesmo personagem do Principal ("Parceiro").
        r.Character(Partner.MemoryName);

        // Sem r.Choose: este nativo não tem IA, então não há nível 2 — o reflexo decide sozinho.
    }
}
