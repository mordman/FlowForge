// Палитра блоков (§6): dxTreeView по 20 группам каталога + поиск + drag&drop на канвас.
import React, { useMemo, useState } from 'react';
import TreeView from 'devextreme-react/tree-view';
import TextBox from 'devextreme-react/text-box';
import { t } from '../i18n';
import type { BlockDescriptor } from '../api/types';
import { categoryColor } from '../canvas/Canvas';

interface PaletteProps {
  blocks: BlockDescriptor[];
  onDropBlock(typeId: string, x: number, y: number): void;
}

interface TreeItem {
  key: string;
  text: string;
  icon?: string;
  expanded?: boolean;
  items?: TreeItem[];
  selectable?: boolean;
}

export default function BlockPalette({ blocks, onDropBlock }: PaletteProps) {
  const [search, setSearch] = useState('');

  const tree = useMemo(() => {
    const q = search.trim().toLowerCase();
    const groups = new Map<string, BlockDescriptor[]>();
    for (const b of blocks) {
      if (q && !`${b.typeId} ${b.displayName ?? ''}`.toLowerCase().includes(q)) continue;
      const cat = b.category ?? b.typeId.split('.')[0];
      groups.set(cat, [...(groups.get(cat) ?? []), b]);
    }
    const items: TreeItem[] = [];
    for (const [cat, list] of [...groups.entries()].sort((a, b) => a[0].localeCompare(b[0]))) {
      items.push({
        key: cat,
        text: `${cat} (${list.length})`,
        expanded: true,
        items: list.map((b) => ({
          key: b.typeId,
          text: b.displayName ?? b.typeId,
        })),
      });
    }
    return items;
  }, [blocks, search]);

  const onDragStart = (e: React.DragEvent, typeId: string) => {
    e.dataTransfer.setData('text/plain', typeId);
    e.dataTransfer.effectAllowed = 'copy';
  };

  return (
    <div style={{ width: 240, borderRight: '1px solid #e2e8f0', display: 'flex', flexDirection: 'column', height: '100%', background: 'white' }}>
      <div style={{ padding: 8 }}>
        <TextBox
          value={search}
          valueChangeEvent="input"
          onValueChanged={(e) => setSearch(e.value ?? '')}
          placeholder={t('ed.search')}
          showClearButton
          stylingMode="outlined"
          width="100%"
        />
      </div>
      <div style={{ flex: 1, overflow: 'auto', padding: '0 4px' }}
           onDragOver={(e) => e.preventDefault()}>
        {tree.map((group) => (
          <div key={group.key} style={{ marginBottom: 6 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 6, padding: '3px 6px' }}>
              <span style={{ display: 'inline-block', width: 10, height: 10, borderRadius: 3, background: categoryColor(group.key + '.x') }} />
              <strong style={{ fontSize: 12, color: '#334155' }}>{group.text}</strong>
            </div>
            {group.items!.map((b) => (
              <div
                key={b.key}
                draggable
                onDragStart={(e) => onDragStart(e, b.key)}
                title={b.key}
                style={{
                  padding: '5px 10px', margin: '1px 4px', borderRadius: 6, cursor: 'grab',
                  border: '1px solid #e2e8f0', background: '#f8fafc', fontSize: 12,
                  userSelect: 'none',
                }}
              >
                {b.text}
              </div>
            ))}
          </div>
        ))}
      </div>
    </div>
  );
}
