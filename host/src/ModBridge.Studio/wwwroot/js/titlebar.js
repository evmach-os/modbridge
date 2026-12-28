// Botões da janela (minimizar, maximizar, fechar). Carrega antes do resto: a janela não tem outra barra, e precisa dar
// para fechar mesmo se a página demorar ou falhar. Arrastar, duplo clique e o menu da janela são do Windows (app-region).

const wv = window.chrome && window.chrome.webview;
const send = (action) => wv && wv.postMessage({ method: 'app/window', params: { action } });
const shape = (path) => `<svg viewBox="0 0 10 10" width="10" height="10" fill="none" stroke="currentColor" aria-hidden="true"><path d="${path}"/></svg>`;
const MAXIMIZE = shape('M.5.5h9v9h-9z');
const RESTORE = shape('M.5 2.5h7v7h-7zM2.5 2.5v-2h7v7h-2');

const box = document.getElementById('window-buttons');
const add = (name, icon, action, extra = '') => {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = `window-button ${extra}`.trim();
  button.title = name;
  button.setAttribute('aria-label', name);
  button.innerHTML = icon;
  button.tabIndex = -1;
  button.addEventListener('click', () => send(action));
  box.appendChild(button);
  return button;
};
add('Minimizar', shape('M0 5h10'), 'minimize');
const size = add('Maximizar', MAXIMIZE, 'maximize');
add('Fechar', shape('M.5.5l9 9M9.5.5l-9 9'), 'close', 'close');

if (wv) {
  wv.addEventListener('message', (event) => {
    const message = event.data;
    if (!message || message.method !== 'app/windowState') return;
    const { maximized, active } = message.params;
    size.innerHTML = maximized ? RESTORE : MAXIMIZE;
    size.title = maximized ? 'Restaurar' : 'Maximizar';
    size.setAttribute('aria-label', size.title);
    document.documentElement.classList.toggle('window-inactive', !active);
  });
}
