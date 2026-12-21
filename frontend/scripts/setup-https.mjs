import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync } from 'node:fs'
import process from 'node:process'
import { fileURLToPath } from 'node:url'

if (!process.env.SFU_E2E_BASE_URL) {
  const folder = new URL('../../.certs/', import.meta.url)
  const certificate = fileURLToPath(new URL('localhost.pem', folder))
  const key = fileURLToPath(new URL('localhost.key', folder))

  if (!existsSync(certificate) || !existsSync(key)) {
    mkdirSync(folder, { recursive: true })
    execFileSync('dotnet', ['dev-certs', 'https', '--export-path', certificate, '--format', 'PEM', '--no-password'], {
      stdio: 'inherit',
    })
  }
}
