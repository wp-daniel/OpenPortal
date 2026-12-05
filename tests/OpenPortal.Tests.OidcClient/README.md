# OIDC browser test client

Run the portal and register a confidential application named `sample-app`. Use `https://localhost:7140` as its base URL and register these endpoints.

| Setting | URL |
| --- | --- |
| Redirect URI | `https://localhost:7140/signin-oidc` |
| Post-logout redirect URI | `https://localhost:7140/signout-callback-oidc` |
| Back-channel logout URI | `https://localhost:7140/signout-backchannel` |

Grant a test user access. Store the client secret locally, then start the sample.

```sh
dotnet user-secrets --project tests/OpenPortal.Tests.OidcClient set OpenPortal:ClientSecret '<issued secret>'
dotnet run --project tests/OpenPortal.Tests.OidcClient -- --urls https://localhost:7140
```

Open `https://localhost:7140` and sign in with the granted account. The sample uses the SDK cookie for `/session` and an access token targeted to the sample API for `/api/me`. The latter accepts only the bearer scheme. Use the **Sign out** button for RP-initiated logout. To test portal-initiated logout, withdraw the grant from another browser session and reload `/session` after the outbox delivers the logout event.

For replicas, supply the same `OpenPortal:RedisConnectionString`, `OpenPortal:Authority` and `OpenPortal:ClientId`
on every instance, and set `OpenPortal:RequireSharedLogoutCache=true`. The sample shares Data Protection keys and
stores logout timestamps atomically in Redis. Use persistent Redis storage and restrict access to the key ring.
Use the public application URL for OIDC callbacks and for the back-channel logout URI.

Set `OpenPortal:ValidateApiTokensOnline=true` to make `/api/me` verify revocation at the portal for every request.
If the portal assigns a custom API audience, set `OpenPortal:ApiAudience` to the same value.

The portal's browser suite builds and starts this sample with test credentials. When `OPENPORTAL_BROWSER_REDIS`
is set, it also starts a second replica and checks the application's cookie after that replica restarts.
