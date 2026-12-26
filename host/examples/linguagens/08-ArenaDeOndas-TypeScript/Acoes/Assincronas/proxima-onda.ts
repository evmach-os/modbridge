import { ONDAS, partida } from "../../Compartilhado/partida";

const RAIO = 8;

export default action("proxima-onda", async (ctx) => {
  const c = partida.centro;
  if (!c || !partida.emAndamento()) {
    ctx.log.warn('não há partida em andamento (rode a ação "iniciar-partida").');
    return;
  }

  partida.fase = "lutando";
  partida.onda++;
  partida.criando = true;
  const total = partida.onda + 1;
  const deitado = ctx.session.capabilityParam("world.query", "up_axis") === "z";
  ctx.log.info(`--- onda ${partida.onda} de ${ONDAS}: ${total} inimigos! ---`);
  for (let i = 1; i <= total; i++) {
    const angulo = (2 * Math.PI * i) / total;
    const [a, b] = [Math.cos(angulo) * RAIO, Math.sin(angulo) * RAIO];
    const onde = deitado ? { x: c.x + a, y: c.y + b, z: c.z } : { x: c.x + a, y: c.y, z: c.z + b };
    try {
      partida.vivos.add((await ctx.session.world.spawnEntity(partida.inimigo, onde, "Inimigo " + i)).id);
    } catch (erro) {
      ctx.log.warn("não deu para criar um inimigo:", String(erro));
    }
    await ctx.sleep(400);
  }
  partida.criando = false;
}, { concurrency: "skip", description: "Cria a próxima onda de inimigos ao redor da arena." });
