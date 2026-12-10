import { expect, test } from '@playwright/test'
import { admin, signIn } from './fixtures.js'

test('required documents must load before the user can accept them', async ({ page }) => {
  await signIn(page, admin)
  const pending = [
    { id: '00000000-0000-0000-0000-000000000001', kind: 'privacy', version: 1, title: 'Required privacy notice' },
    { id: '00000000-0000-0000-0000-000000000002', kind: 'terms', version: 1, title: 'Required terms of use' },
  ]
  await page.route('**/api/auth/session', async (route) => {
    const response = await route.fetch()
    const session = await response.json()
    session.user.pendingLegalDocuments = pending
    await route.fulfill({ response, json: session })
  })

  let privacyAvailable = false
  for (const document of pending) {
    await page.route(`**/api/legal/${document.kind}`, (route) =>
      document.kind === 'privacy' && !privacyAvailable
        ? route.fulfill({ status: 503, json: { title: 'Temporarily unavailable' } })
        : route.fulfill({
          json: { ...document, body: `Text of the ${document.kind} document.`, language: 'en', requiresAcceptance: true },
        }),
    )
  }

  await page.goto('/legal/accept')
  const confirm = page.getByRole('checkbox', { name: 'I have read and accept these documents.' })
  const continueButton = page.getByRole('button', { name: 'Accept and continue' })
  await expect(page.getByText('Text of the terms document.', { exact: true })).toBeVisible()
  await expect(confirm).toBeDisabled()
  await expect(continueButton).toBeDisabled()

  const retry = page.getByRole('button', { name: 'Try again', exact: true })
  await expect(retry).toBeVisible()
  privacyAvailable = true
  await retry.click()
  await expect(page.getByText('Text of the privacy document.', { exact: true })).toBeVisible()
  await expect(continueButton).toBeDisabled()
  await confirm.check()
  await expect(continueButton).toBeEnabled()
})
