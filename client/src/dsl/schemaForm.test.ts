import { describe, expect, it } from 'vitest';
import { classifyProperty, schemaToFormItems } from './schemaForm';
import type { BlockPropertySchema } from '../api/types';

describe('классификация свойств JSON Schema', () => {
  it('boolean → dxCheckBox', () => {
    expect(classifyProperty('enabled', { type: 'boolean' })).toBe('boolean');
  });

  it('number → dxNumberBox', () => {
    expect(classifyProperty('timeoutMs', { type: 'number' })).toBe('number');
  });

  it('enum → dxSelectBox c items', () => {
    const items = schemaToFormItems({ mode: { type: 'string', enum: ['onReceived', 'lastNode'] } as BlockPropertySchema });
    expect(items[0].editorType).toBe('dxSelectBox');
    expect(items[0].editorOptions?.items).toEqual([
      { value: 'onReceived', text: 'onReceived' },
      { value: 'lastNode', text: 'lastNode' },
    ]);
  });

  it('выражение (format=expression / expr в имени) → expression', () => {
    expect(classifyProperty('condition', { type: 'string', format: 'expression' })).toBe('expression');
    expect(classifyProperty('conditionExpr', { type: 'string' })).toBe('expression');
  });

  it('объект/JSON → dxTextArea json', () => {
    expect(classifyProperty('payload', { type: 'object' })).toBe('json');
    expect(classifyProperty('jsonSchema', { type: 'string' })).toBe('json');
  });

  it('label из title схемы', () => {
    const items = schemaToFormItems({ method: { type: 'string', title: 'Метод' } as BlockPropertySchema });
    expect(items[0].label?.text).toBe('Метод');
  });

  it('селектор кредов: items заменяются списком кредов', () => {
    const items = schemaToFormItems(
      { credential: { type: 'string', title: 'Кред' } as BlockPropertySchema },
      ['cred-1', 'cred-2'],
    );
    expect(items[0].editorOptions?.items).toEqual(['cred-1', 'cred-2']);
    expect(items[0].editorType).toBe('dxSelectBox');
  });
});
