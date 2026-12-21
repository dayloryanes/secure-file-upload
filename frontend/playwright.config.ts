import { defineConfig, devices } from '@playwright/test'
import { fileURLToPath } from 'node:url'

const external = process.env.SFU_E2E_BASE_URL
const local = 'https://localhost:5173'
const pathFromConfig = (path: string) => fileURLToPath(new URL(path, import.meta.url))

export default defineConfig({
  testDir: './e2e',
  forbidOnly: !!process.env.CI,
  workers: 1,
  timeout: process.env.SFU_E2E_COMPOSE === '1' ? 180_000 : 45_000,
  use: { baseURL: external ?? local, ignoreHTTPSErrors: true, trace: 'retain-on-failure' },
  projects: [{
    name: 'chromium',
    use: { ...devices['Desktop Chrome'], channel: process.env.SFU_E2E_CHANNEL },
  }],
  webServer: external ? undefined : [
    {
      command: 'dotnet run --no-launch-profile --project ../backend/src/SecureFileUpload.Api --urls https://localhost:7283',
      url: 'https://localhost:7283/healthz',
      timeout: 90_000,
      ignoreHTTPSErrors: true,
      reuseExistingServer: false,
      env: {
        ASPNETCORE_ENVIRONMENT: 'Development',
        DemoAccounts__Enabled: 'true',
        Inspection__Enabled: 'true',
        Storage__Root: pathFromConfig('../.scratch/e2e-data/'),
        ASPNETCORE_Kestrel__Certificates__Default__Path: pathFromConfig('../.certs/localhost.pem'),
        ASPNETCORE_Kestrel__Certificates__Default__KeyPath: pathFromConfig('../.certs/localhost.key'),
      },
    },
    {
      command: 'npm run dev -- --strictPort',
      url: local,
      ignoreHTTPSErrors: true,
      reuseExistingServer: false,
    },
  ],
})
