import { expect, test } from '@playwright/test'
import { admin, create, signIn } from './fixtures.js'

test('finds and manages messages beyond the first delivery queue page', async ({ page }) => {
  test.setTimeout(60_000)
  await signIn(page, admin)

  const prefix = 'paged-outbox-'
  const oldest = `${prefix}00@example.test`
  for (let index = 0; index < 51; index++) {
    const email = `${prefix}${String(index).padStart(2, '0')}@example.test`
    await create(page.request, '/api/admin/invitations', { email })
  }

  await page.goto('/admin/settings?tab=email')
  const search = page.getByRole('searchbox', { name: 'Search', exact: true })
  const oldestRow = page.getByRole('row').filter({ hasText: oldest })
  await search.fill(oldest.toUpperCase())
  await expect(oldestRow).toBeVisible()

  await search.fill(prefix)
  const pager = page.getByRole('navigation', { name: 'Delivery queue' })
  await expect(pager).toContainText('Page 1 of 2 · 51 in all')
  await expect(oldestRow).toHaveCount(0)
  await pager.getByRole('button', { name: 'Next', exact: true }).click()
  await expect(pager).toContainText('Page 2 of 2 · 51 in all')
  await expect(oldestRow).toBeVisible()

  await oldestRow.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByRole('row').filter({ hasText: prefix })).toHaveCount(50)
  await expect(search).toHaveValue(prefix)
  await expect(pager).toHaveCount(0)
})
