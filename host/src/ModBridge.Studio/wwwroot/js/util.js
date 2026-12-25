// Utilitários de DOM, caminhos e tempo.

/**
 * Cria um elemento. props: class, text, title, dataset, attrs, style, html (só para SVG confiável dos ícones),
 * on<Evento> (ex.: onclick), e propriedades comuns (value, checked, type, placeholder, disabled...).
 */
export function h(tag, props, ...children) {
  const el = document.createElement(tag);
  if (props) {
    for (const [key, value] of Object.entries(props)) {
      if (value === undefined || value === null || value === false && key !== 'checked' && key !== 'disabled') {
        continue;
      }

      if (key === 'class') {
        el.className = value;
      } else if (key === 'text') {
        el.textContent = value;
      } else if (key === 'html') {
        el.innerHTML = value;
      } else if (key === 'dataset') {
        Object.assign(el.dataset, value);
      } else if (key === 'attrs') {
        for (const [name, attr] of Object.entries(value)) {
          if (attr !== undefined && attr !== null && attr !== false) {
            el.setAttribute(name, attr === true ? '' : String(attr));
          }
        }
      } else if (key === 'style' && typeof value === 'object') {
        Object.assign(el.style, value);
      } else if (key.startsWith('on') && typeof value === 'function') {
        el.addEventListener(key.slice(2).toLowerCase(), value);
      } else if (key in el) {
        el[key] = value;
      } else {
        el.setAttribute(key, String(value));
      }
    }
  }

  append(el, children);
  return el;
}

function append(el, children) {
  for (const child of children) {
    if (child === null || child === undefined || child === false) {
      continue;
    }

    if (Array.isArray(child)) {
      append(el, child);
    } else if (child instanceof Node) {
      el.appendChild(child);
    } else {
      el.appendChild(document.createTextNode(String(child)));
    }
  }
}

export function clear(el) {
  while (el.firstChild) {
    el.removeChild(el.firstChild);
  }
}

export function debounce(fn, ms) {
  let timer = 0;
  const wrapped = (...args) => {
    clearTimeout(timer);
    timer = setTimeout(() => fn(...args), ms);
  };
  wrapped.cancel = () => clearTimeout(timer);
  return wrapped;
}

/** Agenda no próximo frame (várias chamadas no mesmo frame = uma execução). */
export function rafThrottle(fn) {
  let scheduled = false;
  return () => {
    if (scheduled) {
      return;
    }

    scheduled = true;
    requestAnimationFrame(() => {
      scheduled = false;
      fn();
    });
  };
}

// ---------------------------------------------------------------- caminhos (Windows)

export function normKey(path) {
  return (path || '').replace(/\//g, '\\').replace(/\\+$/, '').toLowerCase();
}

export function samePath(a, b) {
  return !!a && !!b && normKey(a) === normKey(b);
}

export function basename(path) {
  const p = (path || '').replace(/[\\/]+$/, '');
  const i = Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/'));
  return i >= 0 ? p.slice(i + 1) : p;
}

export function dirname(path) {
  const p = (path || '').replace(/[\\/]+$/, '');
  const i = Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/'));
  return i >= 0 ? p.slice(0, i) : '';
}

export function extname(path) {
  const name = basename(path);
  const i = name.lastIndexOf('.');
  return i > 0 ? name.slice(i).toLowerCase() : '';
}

/** Caminho relativo à raiz (com '/'), ou o próprio caminho se estiver fora. */
export function relativeTo(root, path) {
  if (!root || !path) {
    return path || '';
  }

  const r = normKey(root) + '\\';
  if (normKey(path).startsWith(r)) {
    return path.slice(r.length).replace(/\\/g, '/');
  }

  return path;
}

export function isInside(root, path) {
  return !!root && !!path && normKey(path).startsWith(normKey(root) + '\\');
}

// ---------------------------------------------------------------- tempo e texto

function pad(n, size = 2) {
  return String(n).padStart(size, '0');
}

export function formatTime(ms) {
  const d = new Date(ms);
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)}`;
}

export function errorMessage(error) {
  if (!error) {
    return 'Erro desconhecido.';
  }

  if (typeof error === 'string') {
    return error;
  }

  return error.message || String(error);
}

/** Título de um nativo no jogo conectado (native.titles do manifesto); sem jogo ou sem título próprio, o geral. */
export function nativeTitle(native, game) {
  if (!native) return '';
  const own = Object.entries(native.titles || {}).find(([id]) => id.toLowerCase() === String(game || '').toLowerCase());
  return (own && own[1]) || native.title || native.name || native.id;
}

export function plural(n, singular, pluralForm) {
  return `${n} ${n === 1 ? singular : pluralForm || singular + 's'}`;
}

/** Fonte de cancelamento compatível com o CancellationToken do Monaco (para rpc.request). */
export class CancelSource {
  constructor() {
    this._listeners = new Set();
    this.token = {
      isCancellationRequested: false,
      onCancellationRequested: (listener) => {
        this._listeners.add(listener);
        return { dispose: () => this._listeners.delete(listener) };
      },
    };
  }

  cancel() {
    if (this.token.isCancellationRequested) {
      return;
    }

    this.token.isCancellationRequested = true;
    for (const listener of [...this._listeners]) {
      try { listener(); } catch { /* ignora */ }
    }

    this._listeners.clear();
  }
}

/** Identificador C# válido (aproximação; o .NET valida de verdade). */
export function isIdentifier(text) {
  return /^[A-Za-z_\u00C0-\u024F][A-Za-z0-9_\u00C0-\u024F]*$/.test(text || '');
}

/** Sugere um nome de classe (PascalCase) a partir de um texto. */
export function toClassName(text) {
  const parts = (text || '')
    .normalize('NFD').replace(/[\u0300-\u036f]/g, '')
    .split(/[^A-Za-z0-9]+/)
    .filter(Boolean)
    .map((p) => p[0].toUpperCase() + p.slice(1));
  let name = parts.join('');
  if (/^[0-9]/.test(name)) {
    name = '_' + name;
  }

  return name;
}

export function storageGet(key, fallback) {
  try {
    const raw = localStorage.getItem(key);
    return raw === null ? fallback : JSON.parse(raw);
  } catch {
    return fallback;
  }
}

export function storageSet(key, value) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // sem armazenamento: ignora
  }
}
