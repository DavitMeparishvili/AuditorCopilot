import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'path';

// Phase 6 dev-run: bundle the hardened renderer. `base: './'` makes asset URLs relative so Electron's
// loadFile (file:// origin) resolves them. Consumes @auditorcopilot/shared unchanged via the alias (D71);
// react/zustand/signalr resolve from the hub's own node_modules (deduped).
export default defineConfig({
  root: path.resolve(process.cwd(), 'renderer'),
  base: './',
  plugins: [react()],
  resolve: {
    preserveSymlinks: true,
    alias: {
      '@auditorcopilot/shared': path.resolve(process.cwd(), '../shared'),
    },
    dedupe: ['react', 'react-dom', 'zustand', '@microsoft/signalr'],
  },
  build: {
    outDir: path.resolve(process.cwd(), 'dist/renderer'),
    emptyOutDir: true,
  },
});
