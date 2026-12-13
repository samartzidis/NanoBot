import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    open: true,
    port: 8081,
  },
  build: {
    outDir: '../NanoBot/wwwroot',
    // The output folder is outside this project, so Vite would otherwise keep every old bundle in it
    // (and a publish would copy them all to the device). It holds nothing but build output.
    emptyOutDir: true,
  }
})


