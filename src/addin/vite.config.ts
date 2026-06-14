import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'path';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: path.resolve(__dirname, '../backend/AuditorCopilot.Backend/wwwroot'),
    emptyOutDir: true,
    rollupOptions: {
      input: path.resolve(__dirname, 'taskpane.html'),
    },
  },
  server: {
    port: 3000,
  },
});
