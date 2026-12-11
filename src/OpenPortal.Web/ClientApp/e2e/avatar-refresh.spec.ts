import { expect, test } from '@playwright/test'
import { admin, create, password, signIn } from './fixtures.js'

test('a confirmed removal replaces an old local avatar preview', async ({ browser, page }) => {
  const email = 'avatar-refresh@example.test'
  await signIn(page, admin)
  await create(page.request, '/api/admin/users', {
    email, password, firstName: 'Avatar', lastName: 'Refresh', isAdministrator: false,
  })

  await page.context().clearCookies()
  await signIn(page, email)
  await page.goto('/account')
  const image = await page.evaluate('document.createElement("canvas").toDataURL("image/png")') as string
  await page.locator('input[type=file]').setInputFiles({
    name: 'avatar.png',
    mimeType: 'image/png',
    buffer: Buffer.from(image.split(',')[1]!, 'base64'),
  })
  await expect(page.getByRole('button', { name: 'Change picture', exact: true })).toBeVisible()

  const otherContext = await browser.newContext({ baseURL: new URL(page.url()).origin, locale: 'en-US' })
  try {
    const other = await otherContext.newPage()
    await signIn(other, email)
    await other.goto('/account')
    await other.getByRole('button', { name: 'Remove', exact: true }).click()
    await expect(other.getByRole('button', { name: 'Upload picture', exact: true })).toBeVisible()

    await page.getByLabel('First name', { exact: true }).fill('Updated avatar')
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    await expect(page.getByText('Profile saved', { exact: true })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Upload picture', exact: true })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Change picture', exact: true })).toHaveCount(0)
  } finally {
    await otherContext.close()
  }
})
