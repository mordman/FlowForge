// Undo/redo для канваса: снапшоты модели (сериализуемые), стек фиксированного размера.
export class UndoStack<T> {
  private past: T[] = [];
  private future: T[] = [];
  private current: T | null = null;

  constructor(private limit = 100) {}

  /** Зафиксировать состояние ПОСЛЕ применения операции (первый вызов = исходник). */
  push(state: T) {
    this.past.push(this.clone(this.current ?? state));
    if (this.past.length > this.limit) this.past.shift();
    this.current = this.clone(state);
    this.future = [];
  }

  undo(): T | null {
    if (this.past.length === 0) return null;
    const prev = this.past.pop()!;
    if (this.current !== null) this.future.unshift(this.current);
    this.current = this.clone(prev);
    return prev;
  }

  redo(): T | null {
    if (this.future.length === 0) return null;
    const next = this.future.shift()!;
    this.past.push(this.current as T);
    this.current = this.clone(next);
    return next;
  }

  get canUndo() { return this.past.length > 0; }
  get canRedo() { return this.future.length > 0; }
  get depth() { return this.past.length; }

  private clone(s: T): T {
    return JSON.parse(JSON.stringify(s)) as T;
  }
}
