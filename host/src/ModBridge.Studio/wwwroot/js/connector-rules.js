// As contas do mod de cada jogo (connectors.js), sem tela.

const hasMod = (inst) => ((inst && inst.targets) || []).some((t) => t.installedModFile);

/** Falta baixar o mod, e o jogo ainda não tem um: a tela do jogo é só isto. */
export const mustPrepare = (con, inst) => !!(con && con.needed && inst && ['gameFound', 'loaderMissing'].includes(inst.state) && !hasMod(inst));

/** O que dizer do conector em poucas palavras: 'preparing' | 'prepare' | 'missing' (não há o que baixar) | 'update' | null. */
export function connectorState(con, inst) {
  if (!con) return null;
  if (con.phase !== 'idle') return 'preparing';
  if (mustPrepare(con, inst)) return con.offer ? 'prepare' : 'missing';
  return con.offer && (con.installed || hasMod(inst)) ? 'update' : null;
}
