import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Sin ficheros incrustados: la política de seguridad solo admite los que sirve la propia aplicación.
  build: { outDir: '../src/ZeroDeployer.Api/wwwroot', emptyOutDir: true, assetsInlineLimit: 0 },
  server: { proxy: { '/api': process.env.API ?? 'http://localhost:9000' } },
  test: { environment: 'jsdom', include: ['pruebas/**/*.test.{ts,tsx}'], setupFiles: ['pruebas/preparar.ts'] }
});
