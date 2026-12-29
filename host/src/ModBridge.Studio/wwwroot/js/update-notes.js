// As contas do aviso de versão nova, sem tela.

/** O texto de uma release, em pedaços: [{kind: 'title' | 'item' | 'text', text}]. Tira só a marcação mais comum. */
export function parseNotes(text) {
  return String(text || '').split(/\r?\n/).map((line) => line.trim()).filter((line) => line && !/^\**Full Changelog/i.test(line)).map((line) => {
    const [, mark, rest] = line.match(/^(#{1,6}\s+|[*+-]\s+)?(.*)$/);
    const clean = rest.replace(/ by @\S+ in https:\/\/\S+$/, '').replace(/\*\*|__|`/g, '').replace(/\[([^\]]*)\]\([^)]*\)/g, '$1').trim();
    return { kind: !mark ? 'text' : mark[0] === '#' ? 'title' : 'item', text: clean === "What's Changed" ? 'O que mudou' : clean };
  }).filter((part) => part.text);
}

/** "128 MB" */
export const megabytes = (bytes) => `${Math.max(1, Math.round((bytes || 0) / 1048576))} MB`;

/** O que o aviso mostra agora: 'outcome' | 'work' | 'error' | 'new' | null. */
export function barKind(s) {
  if (!s) return null;
  if (s.outcome) return 'outcome';
  if (['downloading', 'testing', 'ready', 'closing'].includes(s.phase)) return 'work';
  if (s.error) return 'error';
  return s.tell && s.newer ? 'new' : null;
}
