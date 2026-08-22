// `defineConfig` vitest/config'ten aliniyor: vite'inkinde `test` bloğu tanimli degil.
import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// API adresi .env dosyasindan gelir (VITE_API_BASE_URL); yoksa yerel varsayilan kullanilir.
// Proxy sayesinde tarayici tarafinda CORS ile ugrasmak gerekmez, ancak backend'de de
// CORS acik tutuldu ki frontend ayri bir origin'den de servis edilebilsin.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: process.env.VITE_API_BASE_URL ?? 'http://localhost:5183',
        changeOrigin: true,
      },
      '/hubs': {
        target: process.env.VITE_API_BASE_URL ?? 'http://localhost:5183',
        changeOrigin: true,
        ws: true,
      },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: true,
  },
  // Testler jsdom altinda kosar; ag cagrilari `fetch` seviyesinde taklit edilir.
  // Amac boru hattini degil SOZLESMEYI dogrulamak: errorCode okumasi, 401'de token
  // temizligi ve rol yeteneklerine gore butonlarin gorunurlugu.
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    css: false,
  },
});
