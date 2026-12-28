import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// FlowForge Admin Panel (M7, ADR-0008) — React-клиент панели управления.
// Сборка: admin/client/dist коммитится (как client/dist в ADR-0007) — admin/server
// раздаёт dist при наличии; CI-джоба admin-client проверяет typecheck/тесты/сборку.
export default defineConfig({
  base: './',   // относительные пути: панель работает и на корне admin/server, и под префиксом reverse-proxy
  plugins: [react()],
  server: {
    port: 5174,
    proxy: {
      // dev-режим: API панели уходит сквозь прокси на admin/server (ASPNETCORE_URLS)
      '/admin/api': { target: process.env.ADMIN_TARGET ?? 'http://localhost:5100', changeOrigin: true },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: false,
    chunkSizeWarningLimit: 2048,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['src/**/*.test.ts', 'src/**/*.test.tsx'],
  },
});
