// JSON Schema блока → items для dxForm (§6 «Панель параметров»: автогенерация
// из JSON Schema). Типы: строка/число/логический/список/мультисписок/дата/
// JSON/выражение/селектор кредов — по схеме и эвристикам (только чтение схем).
import type { dxFormSimpleItem } from 'devextreme/ui/form';
import type { BlockPropertySchema } from '../api/types';

export type FormEditorType =
  | 'text' | 'number' | 'boolean' | 'select' | 'tagbox' | 'date' | 'json' | 'expression' | 'textarea';

export function classifyProperty(name: string, prop: BlockPropertySchema): FormEditorType {
  if (prop.type === 'boolean') return 'boolean';
  if (prop.type === 'number' || prop.type === 'integer') return 'number';
  if (prop.type === 'array') return 'tagbox';
  if (prop.type === 'object') return 'json';
  if (Array.isArray(prop.enum)) return 'select';
  const lower = `${name} ${prop.title ?? ''}`.toLowerCase();
  if (prop.format === 'expression' || lower.includes('expr') || lower.includes('выражен')) return 'expression';
  if (prop.format === 'date' || lower.includes('дата') || lower.includes('date')) return 'date';
  if (typeof prop.default === 'object' && prop.default !== null) return 'json';
  const looksJson = lower.includes('json') || lower.includes('схем') || lower.includes('payload')
    || lower.includes('template') || lower.includes('шаблон');
  if (looksJson) return 'json';
  if ((prop.description ?? '').length > 80) return 'textarea';
  return 'text';
}

const DX_EDITOR: Record<FormEditorType, dxFormSimpleItem['editorType']> = {
  text: 'dxTextBox',
  number: 'dxNumberBox',
  boolean: 'dxCheckBox',
  select: 'dxSelectBox',
  tagbox: 'dxTagBox',
  date: 'dxDateBox',
  json: 'dxTextArea',
  expression: 'dxTextArea',
  textarea: 'dxTextArea',
};

export function schemaToFormItems(
  properties: Record<string, BlockPropertySchema>,
  credentials?: string[],
): dxFormSimpleItem[] {
  const items: dxFormSimpleItem[] = [];
  for (const [name, prop] of Object.entries(properties)) {
    const kind = classifyProperty(name, prop);
    const options: Record<string, unknown> = {};
    if (kind === 'select' && Array.isArray(prop.enum)) {
      options.items = prop.enum.map((v) => ({
        value: v,
        text: (prop.enumTitles && prop.enumTitles[v]) || v,
      }));
    }
    if (kind === 'tagbox' && Array.isArray(prop.enum)) {
      options.items = prop.enum;
    }
    if (kind === 'json') {
      options.height = 120;
      options.placeholder = '{ … }';
    }
    if (kind === 'expression') {
      options.height = 60;
      options.placeholder = '{{ $json.field }}';
    }
    if (kind === 'textarea') {
      options.height = 90;
    }
    items.push({
      dataField: name,
      label: { text: prop.title ?? name },
      editorType: DX_EDITOR[kind],
      editorOptions: options,
    });
  }
  // селектор учётных данных: свойство с «кред»/credential в имени — dxSelectBox со списком
  if (credentials && credentials.length > 0) {
    for (const item of items) {
      if (/кред|credential|секрет|token/i.test(item.dataField ?? '')) {
        item.editorType = 'dxSelectBox';
        item.editorOptions = { items: credentials, allowClear: true } as Record<string, unknown>;
      }
    }
  }
  return items;
}
