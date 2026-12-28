import { lia } from "../Compartilhado/lia";

export default component({
  brain: "lia",
  description: "A Lia conversa pelo chat e age com as ferramentas de companheiro.",
  everyMs: 0, // 0 = só pensa quando algo acontece
  wakeOn: ["player.chat", "companion.interact"],
  system: "Você é Lia, companheira de aventura do jogador. Fale em português, em uma frase curta. "
    + "Se ele pedir uma ação (seguir, parar, ir até um lugar), chame a ferramenta certa.",

  shouldThink: () => lia.id !== null,

  // O que a IA pode fazer no jogo.
  tools: (ctx) => ctx.companionTools(lia.id!),

  // O que a IA fica sabendo.
  perceive(ctx, p, cycle) {
    const e = cycle.trigger.event;
    const disse = e?.type === "player.chat" ? e.data.message : null;
    p.conversation().prompt(disse ? `O jogador disse: "${disse}"` : "O jogador veio falar com você.");
  },

  // A resposta da IA. Sem decision, é um texto.
  async act(ctx, fala: string) {
    if (fala && ctx.session.hasCapability("companion.control")) await ctx.session.companions.say(lia.id!, fala);
    ctx.log.info("Lia: " + fala);
  },

  // Sem a IA (motor fechado, demora): uma frase pronta.
  fallback: (ctx, cycle) => (cycle.trigger.kind === "event" ? "Tô aqui com você!" : null),
});
