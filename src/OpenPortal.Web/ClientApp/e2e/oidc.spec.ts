import { spawn, type ChildProcess } from 'node:child_process'
import { createHash, randomBytes } from 'node:crypto'
import { once } from 'node:events'
import { createServer } from 'node:net'
import { fileURLToPath } from 'node:url'
import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import { admin, change, create, password, signIn, submitSignIn } from './fixtures.js'

const oidcClientProject = fileURLToPath(new URL('../../../../tests/OpenPortal.Tests.OidcClient/', import.meta.url))
const clientId = 'oidc-browser'
const audience = 'urn:sample:browser-api'

test('ASP.NET Core signs in with OIDC, selects an organization and rejects revoked sessions and API tokens', async ({ browser, page, request, baseURL }) => {
  test.setTimeout(75_000)
  const email = 'oidc-browser@example.test'
  await signIn(page, admin)
  const user = await create(page.request, '/api/admin/users', {
    email, password, firstName: 'OIDC', lastName: 'Browser', isAdministrator: false,
  })

  for (const [name, slug] of [['North Office', 'north-office'], ['South Office', 'south-office']]) {
    const organization = await create(page.request, '/api/admin/organizations', { name, slug })
    const member = await change(page.request, 'PUT', `/api/admin/organizations/${organization.id}/members/${user.id}`, { role: 'member' })
    expect(member.status()).toBe(200)
  }

  const sample = await localUrl()
  const registration = await create(page.request, '/api/admin/applications', {
    clientId, displayName: 'OIDC browser sample', baseUrl: sample,
    redirectUris: [`${sample}/signin-oidc`], postLogoutRedirectUris: [`${sample}/signout-callback-oidc`],
    backChannelLogoutUri: `${sample}/signout-backchannel`, organizations: 'required',
  })
  await page.goto('/admin/applications')
  const row = page.getByRole('row').filter({ hasText: 'OIDC browser sample' })
  await row.getByRole('button', { name: 'Actions' }).click()
  await page.getByRole('menuitem', { name: 'Edit', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('tab', { name: 'Access' }).click()
  await dialog.getByLabel('API audience').fill(audience)
  await dialog.getByRole('switch', { name: 'Sign out only the current session' }).click()
  await dialog.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(dialog).toBeHidden()

  const grant = `/api/admin/access/applications/${registration.application.id}/users/${user.id}`
  expect((await change(page.request, 'PUT', grant, {})).status()).toBe(204)

  const redis = process.env.OPENPORTAL_BROWSER_REDIS
  const configuration = { authority: baseURL!, baseUrl: sample, secret: registration.clientSecret, redis }
  const memberContext = await browser.newContext({ viewport: { width: 390, height: 844 }, locale: 'en-US' })
  const running: ChildProcess[] = []
  try {
    await startSample(sample, configuration, request, running)
    const member = await memberContext.newPage()
    await member.goto(`${sample}/session`)
    await expect(member).toHaveURL(/\/sign-in\?/)
    await member.getByRole('button', { name: 'Sign in', exact: true }).click()
    await expect(member.getByLabel('Email')).toBeFocused()
    await submitSignIn(member, email)
    await chooseOrganization(member, 'North Office')
    await expect(member.locator('#organization')).toHaveText('North Office')

    await memberContext.clearCookies({ name: `.OpenPortal.${clientId}` })
    await member.goto(`${sample}/session`)
    await chooseOrganization(member, 'South Office')
    await expect(member.locator('#organization')).toHaveText('South Office')

    await member.getByRole('button', { name: 'Sign out', exact: true }).click()
    await expect(member.getByRole('heading', { name: 'OpenPortal sample' })).toBeVisible()
    await member.getByRole('link', { name: 'Sign in', exact: true }).click()
    await expect(member).toHaveURL(/\/sign-in\?/)
    await submitSignIn(member, email)
    await chooseOrganization(member, 'South Office')
    await expect(member.locator('#organization')).toHaveText('South Office')

    const accessToken = await refreshAccessToken(member.request, baseURL!, sample, registration.clientSecret)
    const bearer = { authorization: `Bearer ${accessToken}` }
    expect((await request.get(`${sample}/api/me`, { headers: bearer })).status()).toBe(200)

    const otherReplica = redis ? await localUrl() : sample
    if (redis) {
      await startSample(otherReplica, configuration, request, running)
      expect((await member.request.get(`${otherReplica}/session`, { maxRedirects: 0 })).status()).toBe(200)
    }

    expect((await change(page.request, 'DELETE', grant)).status()).toBe(204)
    expect((await request.get(`${sample}/api/me`, { headers: bearer })).status()).toBe(401)

    if (redis) {
      await stop(running.pop()!)
      await startSample(otherReplica, configuration, request, running)
    }
    await expect.poll(async () => (await member.request.get(`${otherReplica}/session`, { maxRedirects: 0 })).status()).toBe(302)
    await member.goto(`${sample}/session`)
    await expect(member).toHaveURL(/\/access-denied\?/)
  } finally {
    await Promise.all(running.map(stop))
    await memberContext.close()
  }
})

async function chooseOrganization(page: Page, name: string) {
  const button = page.getByRole('button', { name: new RegExp(name) })
  await expect(button).toBeVisible()
  await button.focus()
  await page.keyboard.press('Enter')
}

async function refreshAccessToken(request: APIRequestContext, authority: string, sample: string, clientSecret: string) {
  const verifier = randomBytes(32).toString('base64url')
  const redirect = `${sample}/signin-oidc`
  const authorization = await request.get(`${authority}/connect/authorize`, {
    maxRedirects: 0,
    params: {
      client_id: clientId, redirect_uri: redirect, response_type: 'code', scope: 'openid offline_access organization',
      code_challenge: createHash('sha256').update(verifier).digest('base64url'), code_challenge_method: 'S256',
      organization: 'south-office', prompt: 'none',
    },
  })
  expect(authorization.status()).toBe(302)
  const code = new URL(authorization.headers().location).searchParams.get('code')
  expect(code).toBeTruthy()

  const token = await request.post(`${authority}/connect/token`, {
    form: { grant_type: 'authorization_code', client_id: clientId, client_secret: clientSecret, code: code!, redirect_uri: redirect, code_verifier: verifier },
  })
  expect(token.status(), await token.text()).toBe(200)
  const { refresh_token } = await token.json()
  expect(refresh_token).toBeTruthy()
  const refresh = await request.post(`${authority}/connect/token`, {
    form: { grant_type: 'refresh_token', client_id: clientId, client_secret: clientSecret, refresh_token },
  })
  expect(refresh.status(), await refresh.text()).toBe(200)
  return (await refresh.json()).access_token as string
}

async function localUrl() {
  const server = createServer()
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  const address = server.address()
  const closed = once(server, 'close')
  server.close()
  await closed
  if (!address || typeof address === 'string') throw new Error('Could not allocate a loopback port')
  return `http://127.0.0.1:${address.port}`
}

async function startSample(
  url: string,
  configuration: { authority: string; baseUrl: string; secret: string; redis?: string },
  request: APIRequestContext,
  running: ChildProcess[],
) {
  const child = spawn('dotnet', ['bin/Debug/net10.0/OpenPortal.Tests.OidcClient.dll', '--urls', url], {
    cwd: oidcClientProject,
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'BrowserTests',
      OpenPortal__Authority: configuration.authority,
      OpenPortal__BaseUrl: configuration.baseUrl,
      OpenPortal__ClientId: clientId,
      OpenPortal__ApiAudience: audience,
      OpenPortal__ClientSecret: configuration.secret,
      OpenPortal__RequireHttpsMetadata: 'false',
      OpenPortal__ValidateApiTokensOnline: 'true',
      OpenPortal__RequireSharedLogoutCache: configuration.redis ? 'true' : 'false',
      OpenPortal__RedisConnectionString: configuration.redis ?? '',
    },
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  running.push(child)
  let diagnostics = ''
  child.stderr?.on('data', (data) => { diagnostics = (diagnostics + String(data)).slice(-3000) })
  child.stdout?.resume()
  await expect.poll(async () => {
    if (child.exitCode !== null) throw new Error(`The sample stopped during startup. ${diagnostics}`)
    try { return (await request.get(url, { timeout: 500 })).status() } catch { return 0 }
  }, { timeout: 15_000 }).toBe(200)
}

async function stop(child: ChildProcess) {
  if (child.exitCode !== null || child.signalCode !== null) return
  const exited = once(child, 'exit')
  child.kill()
  await exited
}
