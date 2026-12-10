import { expect, test } from '@playwright/test'

test('sign-in translations recover after a temporary startup failure', async ({ page }) => {
  let requests = 0
  await page.route('**/api/i18n/messages?lang=en', async (route) => {
    if (++requests === 1) {
      await route.fulfill({ status: 503 })
    } else {
      await route.continue()
    }
  })

  await page.goto('/sign-in')
  await expect(page.getByRole('button', { name: 'Sign in', exact: true })).toBeVisible()
  expect(requests).toBeGreaterThanOrEqual(2)
})
