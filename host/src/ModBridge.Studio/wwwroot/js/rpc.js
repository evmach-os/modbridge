// Ponte JS <-> .NET: JSON-RPC simples sobre window.chrome.webview.postMessage / evento "message".
//   pedido:      {id, method, params}          -> resposta {id, result} | {id, error: {message, code}}
//   notificação: {method, params}               (nos dois sentidos, sem id)
//   cancelamento: notificação "$/cancel" {id}   (quando o CancellationToken do Monaco cancela)
// Métodos documentados em host/src/ModBridge.Studio/README.md.

const webview = window.chrome && window.chrome.webview ? window.chrome.webview : null;
let nextId = 1;
const pending = new Map();
const handlers = new Map();

export class RpcError extends Error {
  constructor(message, code) {
    super(message || 'Erro');
    this.name = 'RpcError';
    this.code = code || null;
  }
}

/** Está rodando dentro do ModBridge Studio (WebView2)? */
export function hasBridge() {
  return webview !== null;
}

/** O erro é um cancelamento (pedido cancelado pelo editor)? */
export function isCancelled(error) {
  return !!error && error.code === 'cancelled';
}

/**
 * Pedido ao .NET. `token` (opcional): CancellationToken do Monaco ou de CancelSource (util.js).
 * @returns {Promise<any>}
 */
export function request(method, params, token) {
  if (!webview) {
    return Promise.reject(new RpcError('A ponte com o .NET não está disponível: abra esta página pelo ModBridge Studio.', 'nobridge'));
  }

  const id = nextId++;
  return new Promise((resolve, reject) => {
    let subscription = null;
    const entry = {
      method,
      resolve,
      reject,
      done() {
        if (subscription) {
          try { subscription.dispose(); } catch { /* ignora */ }
          subscription = null;
        }
      },
    };

    if (token) {
      if (token.isCancellationRequested) {
        reject(new RpcError('Cancelado.', 'cancelled'));
        return;
      }

      subscription = token.onCancellationRequested(() => {
        if (!pending.has(id)) {
          return;
        }

        pending.delete(id);
        entry.done();
        try { webview.postMessage({ method: '$/cancel', params: { id } }); } catch { /* ignora */ }
        reject(new RpcError('Cancelado.', 'cancelled'));
      });
    }

    pending.set(id, entry);
    try {
      webview.postMessage({ id, method, params: params === undefined ? null : params });
    } catch (error) {
      pending.delete(id);
      entry.done();
      reject(new RpcError(`Falha ao enviar ${method}: ${error && error.message ? error.message : error}`, 'send'));
    }
  });
}

/** Notificação ao .NET (sem resposta). */
export function notify(method, params) {
  if (!webview) {
    return;
  }

  try {
    webview.postMessage({ method, params: params === undefined ? null : params });
  } catch (error) {
    console.error('notify', method, error);
  }
}

/** Assina uma notificação do .NET. Devolve a função que cancela a assinatura. */
export function on(method, handler) {
  let list = handlers.get(method);
  if (!list) {
    list = new Set();
    handlers.set(method, list);
  }

  list.add(handler);
  return () => list.delete(handler);
}

if (webview) {
  webview.addEventListener('message', (event) => {
    const message = event.data;
    if (!message || typeof message !== 'object') {
      return;
    }

    if (typeof message.id === 'number' && ('result' in message || 'error' in message)) {
      const entry = pending.get(message.id);
      if (!entry) {
        return;
      }

      pending.delete(message.id);
      entry.done();
      if (message.error) {
        entry.reject(new RpcError(message.error.message, message.error.code));
      } else {
        entry.resolve(message.result);
      }

      return;
    }

    if (typeof message.method === 'string') {
      const list = handlers.get(message.method);
      if (!list) {
        return;
      }

      for (const handler of [...list]) {
        try {
          handler(message.params);
        } catch (error) {
          console.error(`handler de ${message.method}`, error);
        }
      }
    }
  });
}
