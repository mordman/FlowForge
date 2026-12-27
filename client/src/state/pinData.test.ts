import { beforeEach, describe, expect, it } from 'vitest';
import { clearPinData, loadAutoPin, loadPinData, previewContextFor, saveAutoPin, savePinData } from './pinData';

describe('pin data §6 (закреплённые данные — только режим Тест)', () => {
  beforeEach(() => {
    window.localStorage.clear();
  });

  it('roundtrip pin по воркфлоу', () => {
    savePinData('wf-1', { start: [{ json: { a: 1 } }] });
    expect(loadPinData('wf-1')).toEqual({ start: [{ json: { a: 1 } }] });
  });

  it('изоляция воркфлоу: wf-2 не видит pin wf-1', () => {
    savePinData('wf-1', { node: [{ json: { secret: true } }] });
    expect(loadPinData('wf-2')).toEqual({});
  });

  it('clearPinData', () => {
    savePinData('wf-1', { n: [{ json: {} }] });
    clearPinData('wf-1');
    expect(loadPinData('wf-1')).toEqual({});
  });

  it('auto-pin отдельно от ручного pin', () => {
    savePinData('wf-1', { nodeA: [{ json: { src: 'manual' } }] });
    saveAutoPin('wf-1', { nodeA: [{ json: { src: 'auto' } }] });
    expect(loadPinData('wf-1').nodeA[0].json).toEqual({ src: 'manual' });
    expect(loadAutoPin('wf-1').nodeA[0].json).toEqual({ src: 'auto' });
  });

  it('previewContextFor: ручной pin приоритетнее auto-pin; иначе {}', () => {
    savePinData('wf-1', { nodeB: [{ json: { x: 1 } }] });
    saveAutoPin('wf-1', { nodeA: [{ json: { y: 2 } }] });
    const node = { id: 'nodeB', type: 'T', config: {} };
    expect(previewContextFor('wf-1', node)).toEqual({ x: 1 });
    expect(previewContextFor('wf-1', { ...node, id: 'nodeA' }, 'nodeA')).toEqual({ y: 2 });
    expect(previewContextFor('wf-1', { ...node, id: 'nodeZ' })).toEqual({});
  });
});
