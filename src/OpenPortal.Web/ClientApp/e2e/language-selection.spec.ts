import { expect, test } from '@playwright/test'
import { admin, create, password, signIn } from './fixtures.js'

test('a late catalog cannot replace a newer language choice in the browser or account', async ({ page }) => {
  const email = 'language-selection@example.test'
  await signIn(page, admin)
  await create(page.request, '/api/admin/users', {
    email, password, firstName: 'Language', lastName: 'Selection', isAdministrator: false,
  })
  await page.context().clearCookies()
  await signIn(page, email)
  let releaseItalian!: () => void
  const delayed = new Promise<void>((resolve) => { releaseItalian = resolve })
  await page.route('**/api/i18n/messages?lang=it', async (route) => {
    await delayed
    await route.continue()
  })

  await page.getByRole('button', { name: 'Change language' }).click()
  const italianRequest = page.waitForRequest('**/api/i18n/messages?lang=it')
  await page.getByRole('menuitemradio', { name: 'Italiano' }).click()
  await italianRequest

  await page.getByRole('button', { name: 'Change language' }).click()
  await page.getByRole('menuitemradio', { name: 'Español' }).click()
  await expect(page.locator('html')).toHaveAttribute('lang', 'es')

  const italianResponse = page.waitForResponse('**/api/i18n/messages?lang=it')
  releaseItalian()
  await (await italianResponse).finished()
  // Let the catalog reader and the UI update scheduled by the response settle.
  await page.evaluate('new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))')
  await expect(page.locator('html')).toHaveAttribute('lang', 'es')
  expect(await page.evaluate(() => localStorage.getItem('openportal-lang'))).toBe('es')
  await expect.poll(async () => {
    const response = await page.request.get('/api/auth/session')
    return (await response.json()).user.language
  }).toBe('es')
})
