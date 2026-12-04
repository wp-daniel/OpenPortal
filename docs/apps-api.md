# The application API

An application that signs its users in through OpenPortal can also talk to the portal **from its own backend**,
without a user and without the portal's screens: list the people who can open it, grant or withdraw their
access (with the application's roles), and add new colleagues.

The reference, with every endpoint, schema and a "try it" client, is at **`/scalar`** on the portal (the
document behind it is `/openapi/apps.json`). It shows only what applications use: OpenID Connect sign-in,
the application API and the announcement endpoint. The portal's own administration API is not in it.

## 1. Enable it for the application

Nothing is allowed by default. In **Administration → Applications**, edit the application and open the **API**
tab:

| Scope | Allows |
| --- | --- |
| `portal.users.read` | `GET /api/apps/me/users`, `GET /api/apps/me/users/{id}` |
| `portal.access.manage` | `PUT` / `DELETE /api/apps/me/users/{id}/access`, `POST /api/apps/me/users` for an existing account |
| `portal.users.create` | `POST /api/apps/me/users` for a new account (ordinary, never an administrator). Needs `portal.access.manage`. |

Changing the scopes or disabling the application takes effect on the next request, even for tokens already
issued: every call re-reads the application.

## 2. Get a token

The application's client id and secret (shown once at approval, or regenerated in the portal):

```bash
curl -s https://portal.example.com/connect/token \
  -d grant_type=client_credentials \
  -d client_id=orders \
  -d client_secret="$OPENPORTAL_CLIENT_SECRET"
```

Without `scope` the token carries every enabled scope; ask for fewer with `-d "scope=portal.users.read"`. The
answer is an `access_token` valid for a few minutes (`expires_in`); ask for a new one when it expires. There is
no refresh token and no user in it.

## 3. Call the API

```bash
curl -s https://portal.example.com/api/apps/me/users?search=rossi \
  -H "Authorization: Bearer $TOKEN"
```

| Method | Path | What it does |
| --- | --- | --- |
| `GET` | `/api/apps/me` | The application: roles, groups claim setting, enabled scopes. |
| `GET` | `/api/apps/me/users?search=&page=&pageSize=` | Users who can open the application (directly or through a group), with their roles and groups. |
| `GET` | `/api/apps/me/users/{id}` | One of them; 404 for anyone without access. |
| `POST` | `/api/apps/me/users` | Add a person by `email`: an existing account is granted the application; a new one also needs `password`, `firstName`, `lastName`. Optional `roles`. 201 when an account was created. |
| `PUT` | `/api/apps/me/users/{id}/access` | Grant the application to the user personally. `{ "roles": ["sales"] }` sets exactly those roles; no body keeps the existing ones. |
| `DELETE` | `/api/apps/me/users/{id}/access` | Withdraw the personal grant and end the user's sessions in the application. `stillHasAccess` is true when a group still grants it (groups are managed in the portal). |

Errors are `application/problem+json` with an `errorCode`, like the rest of the portal: `access.api_scope_missing`
(403, the token lacks the scope or it was switched off), `access.api_caller_unknown` (403, not an active
application's own token), `access.role_not_found` (400), `identity.duplicate_email` (409), password policy
errors (400).

Every change is in the portal's audit log with the application as the actor. A user's own access token, or a
portal session, never opens these endpoints.

## 4. Single sign-out, your own API and public clients

- **Back-channel logout.** Give the application a *back-channel logout URI* (application dialog; the
  `OpenPortal.Client` package announces `/signout-backchannel` and maps it with
  `app.MapOpenPortalBackChannelLogout()`). When a user signs out of the portal, an administrator signs them out
  everywhere or their access ends, the portal posts a signed `logout_token` (OpenID Connect Back-Channel Logout 1.0, `typ`
  `logout+jwt`) to it; delivery is queued and retried. The package then rejects that user's cookie on the next
  request and, with `RevokeTokensOnSignOut`, revokes its refresh token when the user signs out locally.
  Use durable shared storage for logout timestamps and share Data Protection keys across application replicas.
  Set `OpenPortal:RequireSharedLogoutCache=true` to reject a missing or in-memory cache at startup. The sample's
  Redis implementation of `IOpenPortalLogoutStore` keeps the latest timestamp atomically across replicas.
  Enable **Sign out only the current session** in the application policy once its back-channel endpoint handles `sid`.
  `Oidc:SessionLogoutClients` can also enable this from deployment configuration. For these clients a
  browser sign-in gets its own `sid`, and ending that portal session revokes its tokens and sends logout scoped to
  that session. An application grant withdrawal still ends all of the user's sessions for that application.
  The Access database commits grant withdrawal, token revocation and the logout draft together. If the handoff to
  the delivery queue is interrupted, the scheduled access sweep resumes it. A retry reuses the message ID and
  the original revocation time.
- **Sign-out from the application** goes to `/connect/endsession` with `id_token_hint`; without the hint the
  portal asks the user to confirm, so a link elsewhere cannot sign anyone out.
- **Revocation and introspection**: `/connect/revoke` (any client) and `/connect/introspect` (confidential
  clients). Access tokens are signed JWTs (not encrypted): an application's own API validates them with
  `services.AddAuthentication().AddOpenPortalApiAuthentication(configuration)` against the published keys. User access
  tokens name the client id as their API audience by default. To share one API across known clients, set
  the **API audience** in each application policy, `OpenPortal:ApiAudience` on the API, and pass the allowed
  client IDs to `AddOpenPortalApiAuthentication`. Portal management tokens use `urn:openportal:application-api`.
  During a rolling upgrade `OpenPortal:AllowLegacyAccessTokensWithoutAudience` can temporarily accept older audience-less
  access tokens. The API continues to enforce the audience of tokens that carry one.
  Set `OpenPortal:ValidateApiTokensOnline=true` and configure the confidential client's credentials to check the
  token at the introspection endpoint after local validation. The API rejects inactive tokens and requests whose
  token status the authority cannot confirm. Use the same confidential client that received the user token.
- **Step-up.** Tokens carry `amr` (`pwd`, `mfa`, `hwk`, `user`). Ask for `acr_values=mfa` to require a second
  factor. A user with an enrolled factor and a password-only session verifies TOTP or uses a passkey, then returns to
  the original request. The ID token carries `acr=mfa`. With `prompt=none`, a challenge returns
  `unmet_authentication_requirements`. Require MFA in the application policy or with `Oidc:RequireMultiFactorFor`.

Changing a stored API audience, MFA requirement or session logout setting revokes existing tokens and queues
application logout. When the stored audience is empty, the portal uses `Oidc:ApplicationAudiences:<client-id>` or
the client ID. Deployment-level MFA and session logout settings continue to apply independently.
- **Public clients** (single-page or mobile apps) are chosen when the application is created: PKCE, no secret, no
  application API.

## 5. Consent, devices, secrets and organizations

- **Consent.** Switch on *Ask users for consent* in the application dialog and the first sign-in shows the user
  what the application receives; the answer is remembered. Users withdraw it under **Account → Security →
  Authorized applications**, which also revokes the application's tokens for them.
- **Device flow** (TVs, command-line tools): switch on *Allow the device flow*, then `POST /connect/device` with your
  `client_id` (and secret for a confidential client) returns a `user_code` and `verification_uri` (the portal's
  `/device` page). Poll `/connect/token` with `grant_type=urn:ietf:params:oauth:grant-type:device_code` until the
  user confirms. The same access, organization and legal checks apply as for a browser sign-in.
- **Rotating the secret.** Regenerating the client secret can keep the previous one valid for a while (up to 30
  days): deploy the new secret, then let the old one lapse.
- **Signing keys.** Validate tokens against the JWKS (`jwks_uri` in discovery) and refresh it when an unknown `kid`
  arrives, as the standard handlers do. See [deployment and certificate rollover](deployment.md#docker) for when
  portal instances load and select a successor.
- **Organizations.** Besides `org_id`, `org_slug`, `org_name` and `org_role`, an application that uses
  organizations receives in `role` the roles the member holds *within the chosen organization* (set by the
  organization's admins), merged with those of their grants. An organization may require a second factor: a user
  who signed in with a password alone is sent to verify one before the application gets a code, and refreshing
  fails once the requirement is no longer met.

## 6. Webhooks

Instead of polling, an application can be told when something that concerns it changes. In the dialog's
**Webhook** tab set the URL (HTTPS), pick the events and generate the signing secret (`whsec_…`, shown once).

| Event | When |
| --- | --- |
| `user.updated`, `user.deleted` | a user who can open the application changed or was deleted |
| `access.granted`, `access.revoked`, `access.roles_changed` | access to this application, directly or through a group |
| `group.member_added`, `group.member_removed` | a member of a group granted the application |
| `organization.member_added`, `organization.member_removed`, `organization.member_role_changed` | for applications that use organizations |
| `webhook.test` | the "Send a test" button |

Each delivery is a JSON `POST` signed with [Standard Webhooks](https://www.standardwebhooks.com/): headers
`webhook-id`, `webhook-timestamp`, `webhook-signature` (`v1,<base64 HMAC-SHA256 of "id.timestamp.body">`). Answer
2xx quickly; anything else is retried with growing delays (from 30 seconds up to 3 hours, 10 attempts by default), and the same `webhook-id` may arrive
twice, so handle it idempotently. With `OpenPortal.Client`:

```csharp
app.MapOpenPortalWebhooks("/hooks/openportal", builder.Configuration["OpenPortal:WebhookSecret"]!,
    async (evt, http) => { /* evt.Type, evt.Data */ });
```

`OpenPortalWebhooks.Verify(secret, id, timestamp, signature, body)` does the check alone for other frameworks.
