import { expect, test } from '@playwright/test'
import { admin, change, create, password, signIn } from './fixtures.js'

test('deleting the last item on page two returns to the remaining notifications', async ({ page }) => {
  const email = 'notification-pages@example.test'
  await signIn(page, admin)
  const user = await create(page.request, '/api/admin/users', {
    email, password, firstName: 'Notification', lastName: 'Reader', isAdministrator: false,
  })

  for (let index = 1; index <= 21; index++) {
    const organization = await create(page.request, '/api/admin/organizations', {
      name: `Notification group ${index}`, slug: `notification-group-${index}`,
    })
    const member = await change(page.request, 'PUT', `/api/admin/organizations/${organization.id}/members/${user.id}`, { role: 'member' })
    expect(member.ok(), await member.text()).toBe(true)
  }

  await page.context().clearCookies()
  await signIn(page, email)
  await page.goto('/notifications')
  const rows = page.getByRole('button', { name: 'Delete', exact: true })
  await expect(rows).toHaveCount(20)
  await page.getByRole('button', { name: 'Next', exact: true }).click()
  await expect(page.getByText('Page 2 of 2', { exact: true })).toBeVisible()
  await expect(rows).toHaveCount(1)

  await rows.click()
  await expect(rows).toHaveCount(20)
  await expect(page.getByText('Nothing new', { exact: true })).toHaveCount(0)
})
