// As contas da tela Desempenho: limites, comparação de duas medidas e o traço do gráfico.

import { test } from 'node:test';
import assert from 'node:assert/strict';

const { compare, overLimits, told } = await import('../../src/ModBridge.Studio/wwwroot/js/performance-rules.js');
const { niceTop, pathOf } = await import('../../src/ModBridge.Studio/wwwroot/js/line-chart.js');

const measure = (at, cpu, scene = 'a') => ({ at, machine: { cores: 8 }, parts: { modBridge: { cpuPercent: { mean: cpu }, memoryMb: { mean: 100 } } }, answers: {}, games: [{ game: 'x', version: '1', scenes: [scene] }] });

test('o que não foi medido nunca vira zero', () => {
  assert.equal(told(null, '%'), 'não medido');
  assert.equal(told(undefined, ' ms'), 'não medido');
  assert.equal(told(0, '%'), '0,0%');
});

test('o limite do processador é o de um de 8 núcleos, em qualquer computador', () => {
  assert.equal(overLimits({ cores: 0.15, memoryMb: 255, answerMs: 8 }).percent, false);
  assert.deepEqual(overLimits({ cores: 0.17, memoryMb: 256, answerMs: 8.1 }), { percent: true, memory: true, answer: true });
  assert.deepEqual(overLimits({ cores: null, memoryMb: null, answerMs: null }), { percent: false, memory: false, answer: false });
});

test('compara da mais velha para a mais nova, e avisa quando não são iguais', () => {
  const same = compare(measure(2, 0.5), measure(1, 1));
  assert.deepEqual([same.before.at, same.after.at, same.differs], [1, 2, []]);
  assert.deepEqual(same.rows.map((r) => [r.name, r.before, r.after]), [['Processador do ModBridge', 1, 0.5], ['Memória do ModBridge', 100, 100]]);
  assert.deepEqual(compare(measure(1, 1), measure(2, 1, 'b')).differs, ['o que estava ligado']);
});

test('um segundo sem medida interrompe a linha', () => {
  assert.equal(pathOf([1, 2, null, 3], (i) => i, (v) => v), 'M0.0 1.0L1.0 2.0M3.0 3.0');
  assert.deepEqual([0.7, 1, 24, 41.7, 0].map(niceTop), [0.8, 1, 40, 50, 1]);
});
