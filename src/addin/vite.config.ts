import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'path';

export default defineConfig({
  plugins: [react()],
  resolve: {
    preserveSymlinks: true,
    alias: {
      // Phase 6 (D71): consume the sibling shared source package unchanged. React/zustand/signalr
      // still resolve from the add-in's node_modules (vite's root), deduped below.
      '@auditorcopilot/shared': path.resolve(process.cwd(), '../shared'),
    },
    dedupe: ['react', 'react-dom', 'zustand', '@microsoft/signalr'],
  },
  build: {
    outDir: path.resolve(process.cwd(), '../backend/AuditorCopilot.Backend/wwwroot'),
    emptyOutDir: true,
    rollupOptions: {
      input: path.resolve(process.cwd(), 'taskpane.html'),
    },
  },
  server: {
    port: 3000,
  },
});
