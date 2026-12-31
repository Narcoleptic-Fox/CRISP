import { defineConfig } from 'vitest/config'
import react from '@vitejs/plugin-react'
import { fileURLToPath, URL } from 'node:url'

export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    // Every test starts with mocks that answer nothing and with the real globals.
    mockReset: true,
    unstubGlobals: true,
    setupFiles: './src/test/setup.ts',
  },
})
