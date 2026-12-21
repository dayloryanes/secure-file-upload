import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { execFile } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { promisify } from 'node:util'
import { fixturePdf } from './pdf'

const run = promisify(execFile)
const repository = fileURLToPath(new URL('../../', import.meta.url))

async function signIn(page: Page, role: 'User' | 'Admin') {
  const websocket = page.waitForEvent('websocket', (socket) => socket.url().includes('/api/uploads/status'))
  await page.goto('/')
  const reference = page.getByRole('region', { name: 'Sign in' }).getByRole('region', { name: 'Demo accounts' })
  const email = await reference.getByText(`${role.toLowerCase()}@example.test`, { exact: true }).innerText()
  const password = await reference.getByText(`Demo${role}!2026`, { exact: true }).innerText()
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByText(role, { exact: true })).toBeVisible()
  return websocket
}

async function upload(page: Page, name: string, buffer: Buffer) {
  await page.getByLabel('PDF file').setInputFiles({ name, mimeType: 'application/pdf', buffer })
  await page.getByRole('button', { name: 'Upload PDF' }).click()
  await expect(page.getByText('PDF accepted for inspection.')).toBeVisible()
}

async function verifyDownload(page: Page, name: string, original: Buffer) {
  const downloading = page.waitForEvent('download')
  await page.getByRole('link', { name: `Download ${name}` }).click()
  const download = await downloading
  expect(download.suggestedFilename()).toBe(name)
  expect(await readFile(await download.path())).toEqual(original)
}

test('keeps demo sessions across refresh and signs out', async ({ page }) => {
  expect((await page.request.get('/api/auth/session')).status()).toBe(401)
  await signIn(page, 'User')
  await page.reload()
  await expect(page.getByText('user@example.test')).toBeVisible()
  expect((await page.request.get('/api/auth/admin')).status()).toBe(403)
  await page.getByRole('button', { name: 'Sign out' }).click()
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Demo accounts' })).toBeVisible()
  expect((await page.request.get('/api/auth/session')).status()).toBe(401)
})

test('inspects PDFs live, protects originals, and restores records after refresh', async ({ page, browser, baseURL }) => {
  const admin = await browser.newPage({ baseURL, ignoreHTTPSErrors: true })
  try {
    await signIn(page, 'User')
    await signIn(admin, 'Admin')
    expect((await admin.request.get('/api/auth/admin')).status()).toBe(204)
    const tag = randomUUID().slice(0, 8)
    const approvedName = `approved-${tag}.pdf`
    const rejectedName = `rejected-${tag}.pdf`
    const approvedRow = (actor: Page) => actor.getByRole('row').filter({ hasText: approvedName }).getByText('Approved', { exact: true })
    const rejectedRow = (actor: Page) => actor.getByRole('row').filter({ hasText: rejectedName }).getByText('Rejected', { exact: true })

    const original = fixturePdf()
    await upload(page, approvedName, original)
    await expect(approvedRow(page)).toBeVisible({ timeout: 25_000 })
    await expect(approvedRow(admin)).toBeVisible({ timeout: 25_000 })
    await verifyDownload(page, approvedName, original)
    await verifyDownload(admin, approvedName, original)

    await upload(page, rejectedName, Buffer.from('%PDF-1.7\n'))
    await expect(rejectedRow(page)).toBeVisible({ timeout: 25_000 })
    await expect(rejectedRow(admin)).toBeVisible({ timeout: 25_000 })
    await expect(page.getByRole('link', { name: 'Download ' + rejectedName })).toHaveCount(0)
    await expect(admin.getByRole('link', { name: 'Download ' + rejectedName })).toHaveCount(0)

    if (process.env.SFU_E2E_COMPOSE === '1') {
      const reconnect = page.waitForEvent('websocket', {
        predicate: (socket) => socket.url().includes('/api/uploads/status'),
        timeout: 120_000,
      })
      await run('docker', ['compose', 'up', '-d', '--no-deps', '--force-recreate', '--wait', '--wait-timeout', '100', 'app'],
        { cwd: repository, timeout: 120_000 })
      await reconnect
      expect((await page.request.get('/api/auth/session')).status()).toBe(200)
    }

    await page.reload()
    await expect(approvedRow(page)).toBeVisible()
    await expect(rejectedRow(page)).toBeVisible()
    await verifyDownload(page, approvedName, original)
  } finally {
    await admin.close()
  }
})
