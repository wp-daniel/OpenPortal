import { expect, test } from '@playwright/test'
import { admin, create, signIn } from './fixtures.js'

for (const [resource, placeholder] of [
  ['groups', 'Search groups…'],
  ['organizations', 'Search organizations'],
]) {
  test(`deleting the last row returns to the preceding filtered ${resource} page`, async ({ page }) => {
    await signIn(page, admin)
    const filter = `paged-${resource}`
    for (let index = 1; index <= 26; index++) {
      const name = `${filter}-${String(index).padStart(2, '0')}`
      await create(page.request, `/api/admin/${resource}`, resource === 'organizations' ? { name, slug: name } : { name })
    }

    await page.goto(`/admin/${resource}`)
    const search = page.getByPlaceholder(placeholder, { exact: true })
    await search.fill(filter)
    await expect(page.getByText('Page 1 of 2 · 26 in all', { exact: true })).toBeVisible()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await expect(page.getByText('Page 2 of 2 · 26 in all', { exact: true })).toBeVisible()

    const rows = page.getByRole('row').filter({ hasText: filter })
    await expect(rows).toHaveCount(1)
    await rows.getByRole('button', { name: 'Delete', exact: true }).click()
    const dialog = page.getByRole('alertdialog')
    await dialog.getByRole('button', { name: 'Delete', exact: true }).click()

    await expect(search).toHaveValue(filter)
    await expect(rows).toHaveCount(25)
    await expect(page.getByText('Nothing matches the current filters.', { exact: true })).toHaveCount(0)
  })
}
