import { expect, test } from '@playwright/test'
import { admin, signIn } from './fixtures.js'

test('a saved link to disabled tokens opens the profile tab', async ({ page }) => {
  await signIn(page, admin)
  const session = await page.request.get('/api/auth/session')
  expect(session.ok()).toBe(true)
  expect((await session.json()).features.personalAccessTokens).toBe(false)

  await page.goto('/account?tab=tokens')

  await expect(page.getByRole('tab', { name: 'Tokens', exact: true })).toHaveCount(0)
  await expect(page.getByRole('tab', { name: 'Profile', exact: true })).toHaveAttribute('aria-selected', 'true')
  await expect(page.getByRole('tabpanel', { name: 'Profile', exact: true })).toBeVisible()
})
