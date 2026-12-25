// HeroReflex — o REFLEXO de combate do jogador ("jogador-combate"), nível 1: o cérebro rápido que reage ao perigo a cada
// 250 ms, com ou sem IA, e APRENDE com o que acontece depois.
//
// Os quatro níveis do Player IA (docs/propostas/APRENDIZADO-3-NIVEIS.md e NIVEL-4-E-PLANOS.md):
// 1. ESTE reflexo: olha a situação (Compartilhado/HeroSensing.cs: a ameaça mais urgente, a vida, a fome, a mão, o escudo,
//    a noite...) e escolhe na hora atacar, recuar, bloquear, comer, fugir, arco ou nada (Compartilhado/HeroCombat.cs),
//    pelos PESOS que aprendeu. Enquanto ele age (e por mais 3 s), o piloto automático fica parado e o passo do plano
//    espera — o perigo vem primeiro;
// 2. o "Escolher" do motor-llm (r.Choose abaixo): quando a situação muda de verdade (ameaça nova, a vida caiu de faixa,
//    o creeper começou a chiar), o mesmo modelo do cérebro escolhe a tática dos próximos segundos, sem falar; o reflexo
//    aprende OBSERVANDO essas escolhas — e continua sabendo quando o motor está fechado;
// 3. o cérebro (Cerebros/PlayerMind.cs): desempata necessidades, interpreta o objetivo livre e compõe planos;
// 4. o refletir (também no cérebro): confere se o plano está dando certo e replaneja; depois de cada luta, revê as
//    decisões deste reflexo e SUGERE ajustes de pesos para aprovar no Studio (nada muda sozinho).
// O que ele aprende vira frase na memória global do "Jogador" ("Aprendi: contra creeper perto, recuar costuma dar
// certo") — e a IA usa no pedido.
//
// Opções: "reflexos" (liga/desliga) e "treinoReflexos" (experimenta mais, nunca em perigo crítico). O painel
// "Aprendizado" do Studio mostra os pesos ao vivo e deixa mudar impactos, bom senso e travas sem mexer no código.

using ModBridge.Scripting.Minecraft;

[Reflex(Hero.ReflexName, TickMs = 250)]
public sealed class HeroReflex : ReflexBrain<HeroSense>
{
    protected override void Configure(ReflexBuilder<HeroSense> r, ScriptContext ctx)
    {
        r.Enabled(PlayerOptions.Reflexes(ctx));
        r.Training(PlayerOptions.ReflexTraining(ctx));
        r.Perception(HeroSensing.CreatePerception());
        r.Actions(HeroCombat.Actions);
        r.Impacts(HeroCombat.Impacts);
        HeroCombat.UseDefaults(r);

        // As frases do que aprendeu vão para a memória global do MESMO personagem que o cérebro usa (PlayerMemory.Name).
        r.Character(PlayerMemory.Name);

        // Nível 2: o motor escolhe a tática quando a situação muda, com o modelo e a sessão do cérebro (PlayerMind).
        r.Choose(c => c
            .Motor(sessionOfBrain: PlayerMind.BrainName)
            .OnChange(CombatFeatures.ThreatType, CombatFeatures.ThreatDistance, CombatFeatures.CreeperSwelling, CombatFeatures.MyHealth, HeroFeatures.ArcherDrawing)
            .Role("Você é o próprio jogador no Minecraft, tentando sobreviver sozinho; escolha a melhor reação agora."));
    }
}
