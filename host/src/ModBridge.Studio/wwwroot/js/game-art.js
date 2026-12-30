// A faixa da tela Jogar. O desenho de cada jogo vem do conector dele; sem ele, um fundo liso.

const PLAIN = '<svg viewBox="0 0 900 190" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><defs><linearGradient id="art" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#33383f"/><stop offset="1" stop-color="#5d6570"/></linearGradient></defs><rect width="900" height="190" fill="url(#art)"/></svg>';

/** `own`: o desenho, em data:. Numa <img>, um SVG não roda código. */
export function gameArt(own = null) {
  return own && /^data:image\/(svg\+xml|png);base64,[A-Za-z0-9+/=]+$/.test(own) ? `<img alt="" aria-hidden="true" src="${own}">` : PLAIN;
}
