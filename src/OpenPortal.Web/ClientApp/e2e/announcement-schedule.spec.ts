import { expect, test, type Page } from '@playwright/test'
import { admin, change, signIn } from './fixtures.js'

test.use({ timezoneId: 'America/New_York' })

test('editing announcement text preserves the exact scheduled times during a repeated hour', async ({ page }) => {
  await signIn(page, admin)
  const title = 'Repeated-hour maintenance'
  const created = await change(page.request, 'POST', '/api/admin/announcements', {
    severity: 'info',
    audience: 'signed_in',
    startsAtUtc: '2025-11-02T06:30:45.123456Z',
    endsAtUtc: '2025-11-02T06:55:30.654321Z',
    texts: [{ language: 'en', title }],
  })
  expect(created.status(), await created.text()).toBe(200)
  const announcement = await created.json()

  await page.goto('/admin/announcements')
  await page.getByRole('row').filter({ hasText: title }).getByRole('button', { name: 'Edit', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByLabel('Starts', { exact: true })).toHaveValue('2025-11-02T01:30')
  await expect(dialog.getByLabel('Ends', { exact: true })).toHaveValue('2025-11-02T01:55')
  const editedTitle = 'Maintenance text updated'
  await dialog.getByLabel('Title', { exact: true }).fill(editedTitle)
  const edited = await save(page, announcement.id)
  expect(edited.startsAtUtc).toBe(announcement.startsAtUtc)
  expect(edited.endsAtUtc).toBe(announcement.endsAtUtc)

  await page.getByRole('row').filter({ hasText: editedTitle }).getByRole('button', { name: 'Edit', exact: true }).click()
  await dialog.getByLabel('Ends', { exact: true }).fill('2025-11-02T02:10')
  const rescheduled = await save(page, announcement.id)
  expect(rescheduled.startsAtUtc).toBe(announcement.startsAtUtc)
  expect(new Date(rescheduled.endsAtUtc).toISOString()).toBe('2025-11-02T07:10:00.000Z')
})

async function save(page: Page, id: string) {
  const saved = page.waitForResponse((response) => response.request().method() === 'PUT'
    && new URL(response.url()).pathname === `/api/admin/announcements/${id}`)
  await page.getByRole('dialog').getByRole('button', { name: 'Save', exact: true }).click()
  const response = await saved
  expect(response.ok(), await response.text()).toBe(true)
  await expect(page.getByRole('dialog')).toBeHidden()
  return response.json()
}
