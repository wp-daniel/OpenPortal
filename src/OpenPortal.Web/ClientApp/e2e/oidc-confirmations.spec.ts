import { expect, test } from '@playwright/test'
import { admin, signIn } from './fixtures.js'

const confirmations = [
  {
    page: '/consent?app=Test+App&returnUrl=%2Fconnect%2Fauthorize%3Fscope%3Dopenid',
    button: 'Allow Test App',
    action: '/connect/authorize',
    field: 'consent',
    value: 'granted',
  },
  {
    page: '/device?user_code=ABCD-EFGH&app=Test+App&scope=openid',
    button: 'Approve',
    action: '/connect/verify',
    field: 'decision',
    value: 'approve',
  },
  {
    page: '/sign-out',
    button: 'Sign out',
    action: '/connect/endsession',
    field: 'confirm',
    value: 'true',
  },
]

test('OIDC confirmations can be retried after a temporary antiforgery failure', async ({ page }) => {
  await signIn(page, admin)

  for (const confirmation of confirmations) {
    await test.step(confirmation.action, async () => {
      await page.goto(confirmation.page)
      await page.route('**/api/auth/antiforgery', (route) => route.fulfill({ status: 503 }), { times: 1 })
      await page.route(`**${confirmation.action}`, (route) => route.fulfill({ body: 'Confirmation received' }), { times: 1 })

      const button = page.getByRole('button', { name: confirmation.button, exact: true })
      await button.click()
      await expect(page.getByText('The request failed with status 503.', { exact: true })).toBeVisible()
      await expect(button).toBeEnabled()

      const submitted = page.waitForRequest((request) => request.method() === 'POST' && new URL(request.url()).pathname === confirmation.action)
      await button.click()
      const fields = new URLSearchParams((await submitted).postData() ?? '')
      expect(fields.get(confirmation.field)).toBe(confirmation.value)
      expect(fields.get('__RequestVerificationToken')).toBeTruthy()
      await expect(page.getByText('Confirmation received', { exact: true })).toBeVisible()
    })
  }
})
