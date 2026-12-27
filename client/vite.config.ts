import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// FlowForge client — Vite + React + DevExtreme (§6 ТЗ).
// Сборка: client/dist (коммитится, Gateway раздаёт /app) — CI проверяет сборку и тесты.
export default defineConfig({
  base: '/app/',   // раздача из Gateway: /app → ассеты /app/assets/*
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      // dev-режим: API и SignalR ходят сквозь прокси на локальный Gateway
      '/api': { target: 'http://localhost:5000', changeOrigin: true },
      '/hubs': { target: 'http://localhost:5000', ws: true },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: false,
    chunkSizeWarningLimit: 4096,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['src/**/*.test.ts', 'src/**/*.test.tsx'],
  },
});
