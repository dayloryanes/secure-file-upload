import { readFileSync } from 'node:fs'
import { Agent } from 'node:https'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig(({ command, mode }) => {
  if (command !== 'serve' || mode === 'test') return { plugins: [react()] }

  const cert = readFileSync(new URL('../.certs/localhost.pem', import.meta.url))
  const key = readFileSync(new URL('../.certs/localhost.key', import.meta.url))
  return {
    plugins: [react()],
    server: {
      host: 'localhost',
      https: { cert, key },
      proxy: {
        '/api': {
          target: 'https://localhost:7283',
          ws: true,
          agent: new Agent({ ca: cert }),
        },
      },
    },
  }
})
