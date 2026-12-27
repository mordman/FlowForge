import { describe, expect, it } from 'vitest';
import { UndoStack } from './undoStack';

describe('undo/redo', () => {
  it('push/undo/redo базовый цикл', () => {
    const s = new UndoStack<{ n: number }>();
    s.push({ n: 1 });
    s.push({ n: 2 });
    s.push({ n: 3 });
    expect(s.undo()).toEqual({ n: 2 });
    expect(s.undo()).toEqual({ n: 1 });
    expect(s.redo()).toEqual({ n: 2 });
    expect(s.redo()).toEqual({ n: 3 });
    expect(s.redo()).toBeNull();
  });

  it('undo у исходника → null; canUndo/canRedo', () => {
    const s = new UndoStack<{ v: string }>();
    expect(s.canUndo).toBe(false);
    expect(s.undo()).toBeNull();
    s.push({ v: 'a' });
    expect(s.canUndo).toBe(true);
    s.undo();
    expect(s.canRedo).toBe(true);
  });

  it('новая ветка обрезает redo', () => {
    const s = new UndoStack<{ n: number }>();
    s.push({ n: 1 });
    s.push({ n: 2 });
    s.undo();               // стало 1, redo=[2]
    s.push({ n: 9 });       // ветка перезаписана
    expect(s.canRedo).toBe(false);
    expect(s.redo()).toBeNull();
  });

  it('снапшоты неизменяемы (клонирование)', () => {
    const s = new UndoStack<{ list: number[] }>();
    const a = { list: [1, 2] };
    s.push(a);
    a.list.push(3);
    const back = s.undo();
    expect(back!.list).toEqual([1, 2]);
  });
});
