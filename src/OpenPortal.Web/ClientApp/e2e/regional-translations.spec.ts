import { expect, test } from '@playwright/test'
import { admin, change, signIn } from './fixtures.js'

test.beforeEach(async ({ page }) => {
  await page.route('**/api/i18n/languages', async (route) => {
    const response = await route.fetch()
    const catalog = await response.json()
    catalog.languages.push({ code: 'fr-CA', name: 'Français canadien' })
    await route.fulfill({ response, json: catalog })
  })
})

for (const { pagePath, createPath, updatePath, options, saveLabel } of [
  {
    pagePath: '/admin/legal',
    createPath: '/api/admin/legal/privacy',
    updatePath: '/api/admin/legal',
    options: { requiresAcceptance: false },
    saveLabel: 'Save draft',
  },
  {
    pagePath: '/admin/announcements',
    createPath: '/api/admin/announcements',
    updatePath: '/api/admin/announcements',
    options: { severity: 'info', audience: 'everyone', startsAtUtc: '2099-01-01T09:00:00Z' },
    saveLabel: 'Save',
  },
]) {
  test(`editing English preserves translations in ${pagePath}`, async ({ page }) => {
    await signIn(page, admin)
    const english = { language: 'en', title: 'Regional translations test', body: 'English text' }
    const canadianFrench = { language: 'fr-CA', title: 'Titre canadien', body: 'Texte canadien' }
    const previousLanguage = { language: 'eo', title: 'Antaŭa titolo', body: 'Antaŭa teksto' }
    const response = await change(page.request, 'POST', createPath, {
      ...options, texts: [english, canadianFrench, previousLanguage],
    })
    expect(response.ok(), await response.text()).toBe(true)
    const saved = await response.json()
    const storedFrench = { ...canadianFrench, language: 'fr-ca' }
    expect(saved.texts).toContainEqual(storedFrench)

    await page.goto(pagePath)
    const row = page.getByRole('row').filter({ hasText: pagePath === '/admin/legal' ? 'FR-CA' : english.title })
    await row.getByRole('button', { name: 'Edit', exact: true }).click()
    const editor = page.getByRole('dialog')
    await editor.getByRole('tab', { name: 'Français canadien', exact: true }).click()
    await expect(editor.getByLabel('Title', { exact: true })).toHaveValue(canadianFrench.title)
    await editor.getByRole('tab', { name: 'English', exact: true }).click()
    await editor.getByLabel('Title', { exact: true }).fill('Updated English title')

    const updated = page.waitForResponse((response) =>
      response.request().method() === 'PUT' && new URL(response.url()).pathname === `${updatePath}/${saved.id}`,
    )
    await editor.getByRole('button', { name: saveLabel, exact: true }).click()
    const edited = await updated
    expect(edited.ok(), await edited.text()).toBe(true)
    expect((await edited.json()).texts).toEqual(expect.arrayContaining([
      { ...english, title: 'Updated English title' }, storedFrench, previousLanguage,
    ]))
  })
}
