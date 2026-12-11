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

test('the profile offers a retry after its data fails to load', async ({ page }) => {
  await signIn(page, admin)
  let available = false
  await page.route('**/api/account/profile', (route) =>
    available ? route.continue() : route.fulfill({ status: 503, json: { title: 'Temporarily unavailable' } }),
  )

  await page.goto('/account')
  const profile = page.getByRole('tabpanel', { name: 'Profile' })
  const retry = profile.getByRole('button', { name: 'Try again', exact: true })
  await expect(retry).toBeVisible({ timeout: 10_000 })
  available = true
  await retry.click()
  await expect(profile.getByLabel('First name', { exact: true })).toBeVisible()
  await expect(retry).toHaveCount(0)
})
