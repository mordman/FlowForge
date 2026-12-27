// Живое превью выражения (§2/§6): POST /api/v1/expressions/evaluate, debounce 400 мс.
import React, { useEffect, useRef, useState } from 'react';
import { t } from '../i18n';

interface Props {
  label: string;
  expression: string;
  context: Record<string, unknown>;
  onEvaluate(expression: string, context: Record<string, unknown>): Promise<string | null>;
}

export function ExpressionPreview({ label, expression, context, onEvaluate }: Props) {
  const [result, setResult] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  useEffect(() => {
    if (debounceRef.current) clearTimeout(debounceRef.current);
    if (!expression || !/{{/.test(expression)) {
      setResult(null);
      setError(null);
      return;
    }
    debounceRef.current = setTimeout(async () => {
      setPending(true);
      try {
        const value = await onEvaluate(expression, context);
        if (value === null) {
          setResult(null);
        } else {
          setResult(value);
          setError(null);
        }
      } catch (e) {
        setError((e as Error).message);
        setResult(null);
      } finally {
        setPending(false);
      }
    }, 400);
    return () => { if (debounceRef.current) clearTimeout(debounceRef.current); };
  }, [expression, context, onEvaluate]);

  return (
    <div style={{ marginBottom: 6 }}>
      <div style={{ fontSize: 11, color: '#64748b' }}>
        {label} · {t('ed.expression.preview')} {pending ? '…' : ''}
      </div>
      <code style={{
        display: 'block', marginTop: 2, padding: '3px 6px', borderRadius: 4, fontSize: 11,
        background: error ? '#fef2f2' : result !== null ? '#f0fdf4' : '#f8fafc',
        color: error ? '#dc2626' : result !== null ? '#15803d' : '#64748b',
        whiteSpace: 'pre-wrap', wordBreak: 'break-all',
      }}>
        {error ?? result ?? '—'}
      </code>
    </div>
  );
}
