import { expect, test } from '@playwright/test'

const statuses = [
  ['Pending', 'Pending'],
  ['Inspecting', 'Inspecting'],
  ['Approved', 'Approved'],
  ['Rejected', 'Rejected'],
  ['InspectionFailed', 'Inspection failed'],
] as const

test('keeps upload rows on one line in the dark desktop and mobile layouts', async ({ page }) => {
  const filename = 'Quarterly inspection report '.repeat(8).trim() + '.pdf'
  await page.route('**/api/auth/session', (route) =>
    route.fulfill({ json: { email: 'admin@example.test', role: 'Admin' } }))
  await page.route('**/api/uploads', (route) => route.fulfill({
    json: [
      ...statuses.map(([status], index) => ({
        id: String(index),
        ownerId: 'd6f4a715-0715-4ff9-aa40-2de38d6d7f76',
        name: index === 0 ? filename : `fixture-${index}.pdf`,
        status,
        canDownload: status === 'Approved',
      })),
      {
        id: 'other',
        ownerId: '8ff0170b-79f5-4f07-ac82-1e7bac9e34b0',
        name: 'another-account.pdf',
        status: 'Approved',
        canDownload: true,
      },
    ],
  }))

  await page.setViewportSize({ width: 1280, height: 900 })
  await page.goto('/')

  const account = page.getByRole('region', { name: 'Your account' })
  const form = page.getByRole('region', { name: 'Upload a PDF' })
  const list = page.getByRole('region', { name: 'All uploads' })
  await expect(list.getByText(filename)).toBeVisible()
  await expect(page.locator('html')).toHaveCSS('color-scheme', 'dark')
  for (const panel of [account, form, list]) {
    await expect(panel.getByRole('heading')).toHaveCSS('font-size', '24px')
    await expect(panel).toHaveCSS('border-radius', '6px')
  }
  await expect(list.getByRole('link', { name: 'Download fixture-2.pdf' })).toBeVisible()
  const otherOwnersUpload = list.getByRole('row').filter({ hasText: 'another-account.pdf' })
  await expect(otherOwnersUpload.getByText('8ff0170b-79f5-4f07-ac82-1e7bac9e34b0')).toBeVisible()
  await expect(otherOwnersUpload.getByRole('link', { name: 'Download another-account.pdf' })).toBeVisible()

  const accountBox = (await account.boundingBox())!
  const formBox = (await form.boundingBox())!
  const listBox = (await list.boundingBox())!
  expect(formBox.y).toBeCloseTo(accountBox.y, 0)
  expect(formBox.x).toBeGreaterThan(accountBox.x + accountBox.width)
  expect(listBox.y).toBeGreaterThan(formBox.y + formBox.height)

  const colors = await Promise.all(statuses.map(([, label]) =>
    list.getByText(label, { exact: true }).first().evaluate((badge) => getComputedStyle(badge).backgroundColor)))
  expect(new Set(colors).size).toBe(statuses.length)

  await page.setViewportSize({ width: 390, height: 844 })
  const mobileAccount = (await account.boundingBox())!
  const mobileForm = (await form.boundingBox())!
  const mobileList = (await list.boundingBox())!
  expect(mobileForm.y).toBeGreaterThan(mobileAccount.y + mobileAccount.height)
  expect(mobileList.y).toBeGreaterThan(mobileForm.y + mobileForm.height)
  await expect(list.getByRole('cell', { name: filename })).toHaveCSS('white-space', 'nowrap')
  const scroll = list.getByRole('region', { name: 'Upload records' })
  expect(await scroll.evaluate((element) => element.scrollWidth > element.clientWidth)).toBe(true)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(390)
})
