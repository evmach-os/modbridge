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

function keep() {
  const tower = (x, y, w, color) => `<path d="M${x} 190V${y}l${w / 2}-${w}l${w / 2} ${w}V190z" fill="${color}"/>`;
  const far = [[60, 96, 26], [120, 78, 30], [700, 84, 28], [770, 60, 34], [840, 92, 24]].map(([x, y, w]) => tower(x, y, w, '#6b4a38')).join('');
  const near = [[300, 92, 34], [350, 66, 44], [410, 100, 30]].map(([x, y, w]) => tower(x, y, w, '#2a211f')).join('');
  return `<circle cx="560" cy="74" r="34" fill="#ffcf86"/><circle cx="560" cy="74" r="27" fill="#1d1614"/>${far}<path d="M0 190v-38l180-20 160 22 210-26 170 24 180-18v56z" fill="#3b2c27"/>${near}`
    + '<path d="M0 190v-16l900-8v24z" fill="#171211"/><path d="M612 176l12-44 4 1-9 44z" fill="#c9c2b8"/><path d="M600 178c-4-14 10-16 8-32 12 8 20 18 14 32z" fill="#ff9b3d"/>';
}

function village() {
  const tree = (x, h, lean) => `<path d="M${x} 190L${x + lean} ${190 - h}l3 0L${x + 9} 190z"/><path d="M${x + lean * 0.6 + 3} ${190 - h * 0.6}l${lean > 0 ? -34 : 34}-26M${x + lean * 0.8 + 3} ${190 - h * 0.8}l${lean > 0 ? 26 : -26}-20" stroke="#15130f" stroke-width="3" fill="none"/>`;
  const trees = [[40, 170, 14], [130, 140, -10], [230, 180, 8], [610, 176, -12], [720, 150, 10], [820, 182, -8]].map((t) => tree(...t)).join('');
  return '<circle cx="520" cy="58" r="26" fill="#d9d2b4" opacity=".55"/><path d="M0 190v-40l160-14 200 16 220-22 320 20v40z" fill="#4a4436"/>'
    + '<path d="M380 150V96l52-34 52 34v54z" fill="#2b261d"/><path d="M370 100l62-42 62 42-6 6-56-37-56 37z" fill="#1b1813"/><rect x="418" y="112" width="28" height="38" fill="#e09a3f"/>'
    + `<g fill="#15130f">${trees}</g><path d="M0 190v-14l900-10v24z" fill="#15130f"/>`;
}

const ART = {
  cyberpunk: () => frame('cp', '#14304f', '#d8745a', city()),
  darksouls3: () => frame('ds', '#2b2523', '#a4683f', keep()),
  minecraft: () => frame('mc', '#6fb4ea', '#cfe9fb', blocks()),
  re4: () => frame('r4', '#2c3038', '#7d4436', village()),
  're4-2005': () => frame('re', '#6d6a55', '#a59a78', village()),
  skyrim: () => frame('sk', '#7f97b0', '#dfe7ee', '<path d="M0 190L150 60l80 60L380 20l130 110 90-60 300 120z" fill="#8fa3b8"/><path d="M380 20l46 39-28 6-22 18-26-22-14 4z" fill="#f3f7fb"/><path d="M0 190l210-62 190 40 230-54 270 60v16z" fill="#46586a"/>'),
  vrchat: () => frame('vc', '#1b4d6b', '#69c0c9', '<circle cx="640" cy="104" r="58" fill="#eef8fa"/><path d="M604 158l-14 30 44-20z" fill="#eef8fa"/><circle cx="618" cy="104" r="7" fill="#1b4d6b"/><circle cx="640" cy="104" r="7" fill="#1b4d6b"/><circle cx="662" cy="104" r="7" fill="#1b4d6b"/>'),
};

export function gameArt(gameId) {
  return (ART[gameId] || (() => frame('ou', '#33383f', '#5d6570', '')))();
}
