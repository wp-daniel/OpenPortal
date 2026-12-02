import { expect, test, type APIRequestContext, type Page } from '@playwright/test'

const admin = 'browser-admin@example.test'
const user = 'browser-user@example.test'
const password = 'Portal-Browser-9'
const appName = 'Reporting portal'
const appUrl = 'https://reporting.example.test/'

test('a user requests access and a renewal from Home and an administrator approves both', async ({ browser, page }) => {
  await signIn(page, admin)
  await create(page.request, '/api/admin/users', {
    email: user, password, firstName: 'Browser', lastName: 'User', isAdministrator: false,
  })
  await create(page.request, '/api/admin/applications', {
    clientId: 'reporting-browser', displayName: appName, baseUrl: appUrl,
    redirectUris: [`${appUrl}signin-oidc`], allowAccessRequests: true,
  })

  const memberContext = await browser.newContext({
    baseURL: new URL(page.url()).origin,
    locale: 'en-US',
    timezoneId: 'UTC',
    viewport: { width: 390, height: 844 },
  })
  try {
    const member = await memberContext.newPage()
    await signIn(member, user)
    await expect(member.getByRole('heading', { name: appName })).toBeVisible()
    const open = member.getByRole('link', { name: /Open Reporting portal/ })
    await expect(open).toHaveCount(0)
    await request(member, 'Request access', 'Quarterly reporting')
    await expect(member.getByRole('button', { name: 'Withdraw', exact: true })).toBeVisible()

    await page.goto('/admin/access-requests')
    await approve(page, 'Quarterly reporting', 5)
    await member.reload()
    await expect(open).toHaveAttribute('href', appUrl)
    await request(member, 'Request renewal', 'Next reporting period')
    await expect(member.getByText(/^Renewal requested /)).toBeVisible()

    await page.reload()
    await approve(page, 'Next reporting period', 12)
    await member.reload()
    await expect(open).toHaveAttribute('href', appUrl)
    await expect(member.getByRole('button', { name: 'Request renewal' })).toBeVisible()
  } finally {
    await memberContext.close()
  }
})

test('an administrator can suspend and reactivate an account from the users list', async ({ browser, page }) => {
  const memberEmail = 'browser-suspension@example.test'
  await signIn(page, admin)
  await create(page.request, '/api/admin/users', {
    email: memberEmail, password, firstName: 'Suspension', lastName: 'Test', isAdministrator: false,
  })

  const memberContext = await browser.newContext({ baseURL: new URL(page.url()).origin })
  try {
    const member = await memberContext.newPage()
    await signIn(member, memberEmail)
    await page.goto('/admin/users')
    const row = page.getByRole('row').filter({ hasText: memberEmail })

    await row.getByRole('button', { name: 'Actions' }).click()
    await page.getByRole('menuitem', { name: 'Suspend account' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Suspend account' }).click()
    await expect(row.getByText('Suspended', { exact: true })).toBeVisible()
    await member.reload()
    await expect(member).toHaveURL(/\/sign-in$/)

    await row.getByRole('button', { name: 'Actions' }).click()
    await page.getByRole('menuitem', { name: 'Reactivate account' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Reactivate account' }).click()
    await expect(row.getByText('Unconfirmed', { exact: true })).toBeVisible()
    await signIn(member, memberEmail)
  } finally {
    await memberContext.close()
  }
})

async function signIn(page: Page, email: string) {
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Your applications' })).toBeVisible()
}

async function create(api: APIRequestContext, path: string, data: object) {
  const token = await api.get('/api/auth/antiforgery')
  expect(token.ok()).toBe(true)
  const { headerName, requestToken } = await token.json()
  const response = await api.post(path, { headers: { [headerName]: requestToken }, data })
  expect(response.status(), await response.text()).toBe(201)
}

async function request(page: Page, action: string, reason: string) {
  await page.getByRole('button', { name: action, exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Why do you need it?').fill(reason)
  await dialog.getByRole('button', { name: 'Send request' }).click()
  await expect(dialog).toBeHidden()
}

async function approve(page: Page, reason: string, days: number) {
  const searched = page.waitForResponse(response => {
    const url = new URL(response.url())
    return url.pathname === '/api/admin/access-requests' && url.searchParams.get('search') === reason
  })
  await page.getByPlaceholder('Search people, applications, reasons').fill(reason)
  expect((await searched).ok()).toBe(true)
  const row = page.getByRole('row').filter({ hasText: reason })
  await row.getByRole('button', { name: 'Approve' }).click()
  const dialog = page.getByRole('dialog')
  const date = new Date(Date.now() + days * 86_400_000).toISOString().slice(0, 16)
  await dialog.locator('input[type=datetime-local]').fill(date)
  await dialog.getByRole('button', { name: 'Approve' }).click()
  await expect(dialog).toBeHidden()
  await expect(row).toHaveCount(0)
}
