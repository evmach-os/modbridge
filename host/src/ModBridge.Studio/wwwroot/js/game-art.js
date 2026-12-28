// Faixas ilustradas da tela Jogar: desenhos simples, feitos aqui (nada é copiado dos jogos).

const frame = (id, top, bottom, body) => `<svg viewBox="0 0 900 190" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><defs><linearGradient id="art-${id}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${top}"/><stop offset="1" stop-color="${bottom}"/></linearGradient></defs><rect width="900" height="190" fill="url(#art-${id})"/>${body}</svg>`;

function city() {
  let out = '<circle cx="640" cy="112" r="42" fill="#ffd9a0"/>';
  [['#8a5a68', 120, 46], ['#4a4260', 145, 60], ['#1f2a44', 175, 74]].forEach(([color, base, width], row) => {
    for (let x = -10, i = row * 3; x < 910; i++) {
      const height = 24 + ((i * 73) % 11) * (5 + row * 3);
      out += `<rect x="${x}" y="${base - height}" width="${width}" height="200" fill="${color}"/>`;
      if (row === 2) {
        for (let k = 0; k < 4; k++) {
          if ((i + k) % 3) out += `<rect x="${x + 12 + (k % 2) * 30}" y="${base - height + 12 + (k >> 1) * 20}" width="8" height="11" fill="#ffd27a"/>`;
        }
      }

      x += width + (row === 2 ? 8 : 2);
    }
  });
  return out;
}

function blocks() {
  const heights = [70, 82, 96, 110, 96, 84, 70, 58, 70, 84, 98, 112, 98, 84, 72];
  const ground = heights.map((h, i) => `<rect x="${i * 60}" y="${190 - h}" width="60" height="${h}" fill="#7a5a3c"/><rect x="${i * 60}" y="${190 - h}" width="60" height="18" fill="#5da24a"/>`).join('');
  return `<rect x="690" y="26" width="46" height="46" fill="#fff2b8"/>${ground}<path d="M180 60h70v36h-18v20h-34V96h-18z" fill="#3f7d38"/><rect x="207" y="104" width="16" height="20" fill="#5c4027"/>`;
}

const ART = {
  cyberpunk: () => frame('cp', '#14304f', '#d8745a', city()),
  minecraft: () => frame('mc', '#6fb4ea', '#cfe9fb', blocks()),
  skyrim: () => frame('sk', '#7f97b0', '#dfe7ee', '<path d="M0 190L150 60l80 60L380 20l130 110 90-60 300 120z" fill="#8fa3b8"/><path d="M380 20l46 39-28 6-22 18-26-22-14 4z" fill="#f3f7fb"/><path d="M0 190l210-62 190 40 230-54 270 60v16z" fill="#46586a"/>'),
  vrchat: () => frame('vc', '#1b4d6b', '#69c0c9', '<circle cx="640" cy="104" r="58" fill="#eef8fa"/><path d="M604 158l-14 30 44-20z" fill="#eef8fa"/><circle cx="618" cy="104" r="7" fill="#1b4d6b"/><circle cx="640" cy="104" r="7" fill="#1b4d6b"/><circle cx="662" cy="104" r="7" fill="#1b4d6b"/>'),
};

export function gameArt(gameId) {
  return (ART[gameId] || (() => frame('ou', '#33383f', '#5d6570', '')))();
}
