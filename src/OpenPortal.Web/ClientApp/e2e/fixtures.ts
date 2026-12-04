import { expect, type APIRequestContext, type Page } from '@playwright/test'

export const admin = 'browser-admin@example.test'
export const password = 'Portal-Browser-9'

export async function submitSignIn(page: Page, email: string) {
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
}

export async function signIn(page: Page, email: string) {
  await page.goto('/sign-in')
  await submitSignIn(page, email)
  await expect(page.getByRole('heading', { name: 'Your applications' })).toBeVisible()
}

export async function change(api: APIRequestContext, method: 'POST' | 'PUT' | 'DELETE', path: string, data?: object) {
  const token = await api.get('/api/auth/antiforgery')
  expect(token.ok()).toBe(true)
  const { headerName, requestToken } = await token.json()
  return api.fetch(path, { method, headers: { [headerName]: requestToken }, data })
}

export async function create(api: APIRequestContext, path: string, data: object) {
  const response = await change(api, 'POST', path, data)
  expect(response.status(), await response.text()).toBe(201)
  return response.json()
}
