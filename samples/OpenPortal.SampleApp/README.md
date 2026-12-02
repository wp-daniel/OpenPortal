# OpenPortal sample application

Run the portal and register a confidential application named `sample-app`. Use `https://localhost:7140` as its base URL and register these endpoints.

| Setting | URL |
| --- | --- |
| Redirect URI | `https://localhost:7140/signin-oidc` |
| Post-logout redirect URI | `https://localhost:7140/signout-callback-oidc` |
| Back-channel logout URI | `https://localhost:7140/signout-backchannel` |

Grant a test user access. Store the client secret locally, then start the sample.

```sh
dotnet user-secrets --project samples/OpenPortal.SampleApp set OpenPortal:ClientSecret '<issued secret>'
dotnet run --project samples/OpenPortal.SampleApp -- --urls https://localhost:7140
```

Open `https://localhost:7140` and sign in with the granted account. The sample uses the SDK cookie for `/session` and an access token targeted to the sample API for `/api/me`. The latter accepts only the bearer scheme. Use the **Sign out** button for RP-initiated logout. To test portal-initiated logout, withdraw the grant from another browser session and reload `/session` after the outbox delivers the logout event.
