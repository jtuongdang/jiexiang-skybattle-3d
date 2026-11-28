import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'node:path';

export default defineConfig({
  base: '/admin/',
  plugins: [react()],
  build: {
    outDir: path.resolve(__dirname, '../../backend/SkyBattle3D.Api/wwwroot/admin'),
    emptyOutDir: true
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://127.0.0.1:5180',
      '/health': 'http://127.0.0.1:5180'
    }
  }
});
