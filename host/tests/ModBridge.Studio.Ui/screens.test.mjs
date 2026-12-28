// Todas as telas, nos dois modos e temas e em três larguras: nada sai do lugar, desalinha ou dá erro. Precisa de um Edge ou
// Chrome e do Studio já compilado uma vez (o Monaco vem no build); sem eles, é pulado.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { browserPath, builtRoot, runScreens } from './screens.mjs';

const skip = browserPath() ? (builtRoot() ? false : 'compile o ModBridge.Studio antes') : 'nenhum Edge ou Chrome aqui';
const SIZES = [[820, 560], [1280, 820], [1920, 1080]];

test('telas', { skip, concurrency: 3 }, async (t) => {
  const cases = SIZES.flatMap(([width, height]) => ['studio', 'jogar'].flatMap((mode) => ['dark', 'light'].map((theme) => ({ width, height, mode, theme }))));
  await Promise.all(cases.map((options) => t.test(`${options.mode} ${options.width}x${options.height} ${options.theme}`, async () => {
    const { screens, errors } = await runScreens(options);
    assert.deepEqual(errors, []);
    assert.deepEqual(Object.entries(screens).filter(([, s]) => s.issues.length).map(([name, s]) => `${name}: ${s.issues.join('; ')}`), []);
  })));
});
