import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { defineConfig, devices } from '@playwright/test'

const state = mkdtempSync(join(tmpdir(), 'openportal-browser-'))
process.once('exit', () => rmSync(state, { recursive: true, force: true, maxRetries: 3 }))

const port = Number(process.env.OPENPORTAL_BROWSER_PORT ?? '5186')
if (!Number.isInteger(port) || port < 1 || port > 65_535) {
  throw new Error('OPENPORTAL_BROWSER_PORT must be a valid TCP port')
}
const baseURL = `http://127.0.0.1:${port}`

export default defineConfig({
  testDir: './e2e',
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL,
    locale: 'en-US',
    timezoneId: 'UTC',
    trace: 'retain-on-failure',
    launchOptions: { executablePath: process.env.OPENPORTAL_BROWSER_EXECUTABLE },
  },
  webServer: {
    command: `dotnet ./bin/Debug/net10.0/OpenPortal.Web.dll --urls ${baseURL} --webroot ClientApp/dist`,
    cwd: '..',
    url: `${baseURL}/health/ready`,
    timeout: 90_000,
    env: {
      ASPNETCORE_ENVIRONMENT: 'BrowserTests',
      DOTNET_ENVIRONMENT: 'BrowserTests',
      Database__Provider: 'Sqlite',
      Database__MigrateOnStartup: 'true',
      ConnectionStrings__OpenPortal: `Data Source=${join(state, 'portal.db')}`,
      DataProtection__KeysPath: join(state, 'data-protection'),
      Identity__Cookie__RequireSecure: 'false',
      IdentityModule__Cookie__RequireSecure: 'false',
      Oidc__UseEphemeralKeys: 'true',
      Outbox__DispatchInline: 'true',
      Email__From: 'portal@example.test',
      Email__PickupDirectory: join(state, 'mail'),
      BootstrapAdmin__Enabled: 'true',
      BootstrapAdmin__Email: 'browser-admin@example.test',
      BootstrapAdmin__Password: 'Portal-Browser-9',
      // The browser contexts share the loopback address while testing independent flows.
      RateLimiting__SignIn__PermitLimit: '30',
      RateLimiting__General__PermitLimit: '3000',
    },
  },
})
