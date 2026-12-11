import { expect, test } from '@playwright/test'
import { admin, change, create, signIn } from './fixtures.js'

test.use({ timezoneId: 'America/New_York' })

test('editing a review schedule preserves its next run unless the date changes', async ({ page }) => {
  await signIn(page, admin)
  const appName = 'Repeated-hour review'
  const { application } = await create(page.request, '/api/admin/applications', {
    clientId: 'review-schedule-browser',
    displayName: appName,
    baseUrl: 'https://review-schedule.example.test/',
    redirectUris: ['https://review-schedule.example.test/signin-oidc'],
  })
  const group = await create(page.request, '/api/admin/groups', { name: 'Review schedule owners' })
  const path = `/api/admin/access-reviews/schedules/${application.id}`
  const schedule = { ownerGroupId: group.id, intervalDays: 30, dueDays: 7 }
  const created = await change(page.request, 'PUT', path, {
    ...schedule,
    nextRunAtUtc: '2027-11-07T06:30:45.123456Z',
  })
  expect(created.ok(), await created.text()).toBe(true)
  const original = await created.json()

  await page.goto('/admin/access-reviews')
  const edit = page.getByRole('listitem').filter({ hasText: appName }).getByRole('button', { name: 'Edit', exact: true })
  const dialog = page.getByRole('dialog')
  const next = dialog.getByLabel('Next run', { exact: true })
  await edit.click()
  await expect(next).toHaveValue('2027-11-07T01:30')
  await dialog.getByLabel('Repeat every (days)', { exact: true }).fill('45')
  const updated = await save()
  expect(updated.intervalDays).toBe(45)
  expect(updated.nextRunAtUtc).toBe(original.nextRunAtUtc)

  await edit.click()
  await next.fill('2027-11-07T02:10')
  const rescheduled = await save()
  expect(new Date(rescheduled.nextRunAtUtc).toISOString()).toBe('2027-11-07T07:10:00.000Z')

  await edit.click()
  await expect(next).toHaveValue('2027-11-07T02:10')
  const advanced = await change(page.request, 'PUT', path, {
    ...schedule,
    intervalDays: 45,
    nextRunAtUtc: '2027-12-22T07:10:00Z',
  })
  expect(advanced.ok(), await advanced.text()).toBe(true)
  const latest = await advanced.json()
  await dialog.getByLabel('Time to complete (days)', { exact: true }).fill('8')
  const saved = await save()
  expect(saved.dueDays).toBe(8)
  expect(saved.nextRunAtUtc).toBe(latest.nextRunAtUtc)

  async function save() {
    const saved = page.waitForResponse((response) =>
      response.request().method() === 'PUT' && new URL(response.url()).pathname === path,
    )
    await dialog.getByRole('button', { name: 'Save', exact: true }).click()
    const response = await saved
    expect(response.ok(), await response.text()).toBe(true)
    await expect(dialog).toBeHidden()
    return response.json()
  }
})
