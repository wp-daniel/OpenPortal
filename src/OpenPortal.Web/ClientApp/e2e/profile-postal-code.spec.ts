import { expect, test } from '@playwright/test'
import { admin, create, password, signIn } from './fixtures.js'

test('postal lookup ignores an old response and preserves a manually chosen city', async ({ page }) => {
  const email = 'postal-code@example.test'
  await signIn(page, admin)
  await create(page.request, '/api/admin/users', {
    email, password, firstName: 'Postal', lastName: 'Test', country: 'IT', isAdministrator: false,
  })

  let releaseOldLookup!: () => void
  const oldLookup = new Promise<void>((resolve) => { releaseOldLookup = resolve })
  await page.route('**/api/geo/postal-codes/IT/20121', async (route) => {
    await oldLookup
    await route.fulfill({ json: { available: true, places: [{ city: 'Milano', region: null, postalCode: '20121' }] } })
  })
  await page.route('**/api/geo/postal-codes/IT/00118', (route) =>
    route.fulfill({ json: { available: true, places: [{ city: 'Roma', region: null, postalCode: '00118' }] } }),
  )

  await page.context().clearCookies()
  await signIn(page, email)
  await page.goto('/account')
  const postalCode = page.getByLabel('Postal code', { exact: true })
  const city = page.getByRole('combobox', { name: 'City', exact: true })
  await expect(postalCode).toBeVisible()

  const now = new Date()
  await page.clock.install({ time: now })
  await page.clock.pauseAt(new Date(now.getTime() + 1000))
  const sent = page.waitForRequest('**/api/geo/postal-codes/IT/20121')
  await postalCode.fill('20121')
  await page.clock.runFor(450)
  await sent

  await postalCode.fill('00118')
  const obsolete = page.waitForResponse('**/api/geo/postal-codes/IT/20121')
  releaseOldLookup()
  await (await obsolete).finished()
  await page.clock.runFor(100)
  await expect(city).toHaveText('Choose or type the city')

  await page.clock.resume()
  await expect(city).toHaveText('Roma')

  await page.route('**/api/geo/cities?**', (route) => route.fulfill({ json: { available: true, places: [] } }))
  await page.route('**/api/geo/postal-codes/IT/00119', (route) =>
    route.fulfill({ json: { available: true, places: [{ city: 'Ostia', region: null, postalCode: '00119' }] } }),
  )
  await city.click()
  await page.getByPlaceholder('Search a city…').fill('Manual city')
  await page.getByRole('option', { name: 'Use “Manual city”', exact: true }).click()
  await postalCode.fill('00119')
  await expect(page.getByText('Ostia', { exact: true })).toBeVisible()
  await expect(city).toHaveText('Manual city')

  const saved = page.waitForResponse((response) =>
    response.request().method() === 'PUT' && new URL(response.url()).pathname === '/api/account/profile',
  )
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  const response = await saved
  expect(response.ok(), await response.text()).toBe(true)
  expect(await response.json()).toMatchObject({ city: 'Manual city', postalCode: '00119' })
})
