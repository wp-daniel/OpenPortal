import { expect, test } from '@playwright/test'
import { admin, change, signIn } from './fixtures.js'

test('the idle timer waits for the server to confirm the session has ended', async ({ page }) => {
  await page.clock.install()
  await page.route('**/api/auth/session', async (route) => {
    const response = await route.fetch()
    const session = await response.json()
    session.features.idleTimeoutMinutes = 5
    await route.fulfill({ response, json: session })
  })

  await signIn(page, admin)
  await page.reload()
  await expect(page.getByRole('heading', { name: 'Your applications' })).toBeVisible()

  const nextStatus = () => page.waitForResponse((response) => new URL(response.url()).pathname === '/api/auth/session'
    && response.request().headers()['x-background-request'] !== undefined, { timeout: 8000 })
  const signedOut = page.getByText('You were signed out after a period of inactivity.', { exact: true })

  const active = nextStatus()
  await page.clock.fastForward(6 * 60_000)
  expect((await (await active).json()).isAuthenticated).toBe(true)
  await expect(page).toHaveURL((url) => url.pathname === '/')
  await expect(signedOut).toHaveCount(0)

  expect((await change(page.request, 'POST', '/api/auth/logout')).status()).toBe(204)
  const ended = nextStatus()
  await page.clock.fastForward(10_000)
  expect((await (await ended).json()).isAuthenticated).toBe(false)
  await expect(page).toHaveURL(/\/sign-in$/)
  await expect(signedOut).toBeVisible()
})
