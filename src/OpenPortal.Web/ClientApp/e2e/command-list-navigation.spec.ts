import { expect, test } from '@playwright/test'
import { admin, create, password, signIn } from './fixtures.js'

test('the command palette replaces an active filter on the current administration list', async ({ page }) => {
  await signIn(page, admin)
  const memberEmail = 'palette-member@example.test'
  await create(page.request, '/api/admin/users', {
    email: memberEmail, password, firstName: 'Palette', lastName: 'Member', isAdministrator: false,
  })

  for (const name of ['Old palette group', 'New palette group']) {
    await create(page.request, '/api/admin/groups', { name })
  }
  for (const slug of ['old-palette-org', 'new-palette-org']) {
    await create(page.request, '/api/admin/organizations', { name: slug, slug })
  }

  for (const [resource, placeholder, previous, target] of [
    ['users', 'Email or display name', admin, memberEmail],
    ['groups', 'Search groups…', 'Old palette group', 'New palette group'],
    ['organizations', 'Search organizations', 'old-palette-org', 'new-palette-org'],
  ]) {
    await page.goto(`/admin/${resource}`)
    const filter = page.getByPlaceholder(placeholder, { exact: true })
    const dialog = page.getByRole('dialog', { name: 'Search the portal' })

    // Repeat from the same URL with a different filter typed locally.
    for (let selection = 0; selection < 2; selection++) {
      await filter.fill(previous)
      await expect(page.getByRole('row').filter({ hasText: previous })).toBeVisible()
      await expect(page.getByRole('row').filter({ hasText: target })).toHaveCount(0)

      await page.keyboard.press('Control+k')
      await dialog.getByPlaceholder('Type a page, a name or an address…').fill(target)
      await dialog.getByRole('option').filter({ hasText: target }).click()

      await expect(filter).toHaveValue(target)
      await expect(page.getByRole('row').filter({ hasText: target })).toBeVisible()
      await expect(page.getByRole('row').filter({ hasText: previous })).toHaveCount(0)
    }
  }
})
