// O registro detalhado: uma escolha só, para todos os jogos, na aba Registro de cada um e no Diagnóstico.

import * as rpc from './rpc.js';
import { toast } from './dialogs.js';
import { errorMessage } from './util.js';
import { setRow, toggle } from './ui.js';

export function logDetailRow() {
  const change = async (on) => {
    input.disabled = true;
    try {
      input.checked = (await rpc.request('diagnostics/detail', { on })).on;
    } catch (error) {
      if (on !== null) input.checked = !on;
      toast(errorMessage(error), 'error');
    }
    input.disabled = false;
  };
  const input = toggle({ label: 'Registro detalhado', onChange: change });
  change(null);
  return setRow('Registro detalhado', 'Para investigar um problema: anota mais do que acontece no jogo e onde ele falhou. Vale para todos os jogos, até com um aberto, e pode deixá-lo um pouco mais lento', input);
}
