/**
 * Every API type the client exchanges with the server.
 *
 * These are hand-written mirrors of the backend contracts rather than a generated copy. The generator would
 * need the compiled server on every build; this file costs one manual edit per contract change, which the
 * type checker then verifies in both directions the moment either side drifts.
 *
 * All properties are camelCase because the API serializes with the Web defaults.
 */

// ---------------------------------------------------------------------------
// Problem details. Every non-2xx response carries one of these.
// ---------------------------------------------------------------------------

export interface ValidationProblemDetails {
  readonly type?: string
  readonly title?: string
  readonly status?: number
  readonly detail?: string
  readonly instance?: string
  readonly traceId?: string
  readonly errorCode?: string
  readonly errors?: Record<string, readonly string[]>
}

// ---------------------------------------------------------------------------
// Session and account.
// ---------------------------------------------------------------------------

export interface SessionUser {
  readonly id: string
  readonly email: string
  readonly displayName: string
  readonly emailConfirmed: boolean
  readonly roles: readonly string[]
  readonly language: string | null
  /** When the profile picture last changed; null when there is none. Versions the avatar URL. */
  readonly avatarUpdatedAtUtc: string | null
  /** Keys of the portal pages the user may open (every page for an administrator). */
  readonly pages: readonly string[]
  /** Versions of the privacy notice or terms in force the account must still accept, before anything else. */
  readonly pendingLegalDocuments: readonly PendingLegalDocument[]
  /** When the account will be deleted, if its owner asked for it (they can still cancel). */
  readonly deletionScheduledAtUtc: string | null
  /** The administrator acting as this account, in a support session. */
  readonly impersonator: SessionImpersonator | null
  /** The portal requires a second factor of this account and it has none yet: only the setup is offered. */
  readonly twoFactorSetupRequired: boolean
  /** How this session was established (RFC 8176: `pwd`, `mfa`, `hwk`…). */
  readonly authenticationMethods: readonly string[]
  /** When the person last proved who they are in this session (unchanged by refreshed sign-ins); null when unknown. */
  readonly authenticatedAtUtc: string | null
}

export interface SessionImpersonator {
  readonly id: string
  readonly email: string | null
  readonly startedAtUtc: string
  readonly endsAtUtc: string
}

/** Optional features the portal offers. */
export interface SessionFeatures {
  readonly selfDeletion: boolean
  readonly personalAccessTokens: boolean
  /** Minutes without activity after which the session ends (0: never); the client warns before. */
  readonly idleTimeoutMinutes: number
}

/**
 * The password policy the server enforces, published through the session endpoint.
 *
 * Sent even to anonymous callers: the sign-in and change-password forms need it before anyone is signed in.
 * It describes configuration, not account data, so there is nothing here to protect.
 */
export interface PasswordPolicy {
  readonly requiredLength: number
  readonly requiredUniqueChars: number
  readonly requireLowercase: boolean
  readonly requireUppercase: boolean
  readonly requireDigit: boolean
  readonly requireNonAlphanumeric: boolean
}

/** Whether the sign-in page offers to create an account. Public, like the password policy. */
export interface RegistrationInfo {
  readonly enabled: boolean
  readonly requiresApproval: boolean
  /** Whether the sign-in page offers "forgot your password?" (it needs email delivery). */
  readonly passwordReset: boolean
  /** Whether the sign-in page offers "sign in with a passkey". */
  readonly passkeys: boolean
  /** The external providers the sign-in page offers ("continue with Google"). */
  readonly externalProviders: readonly ExternalProviderInfo[]
}

export type ExternalProviderKey = 'google' | 'microsoft'

export interface ExternalProviderInfo {
  readonly key: ExternalProviderKey
  readonly displayName: string
}

/** An external account connected to a portal account. */
export interface ExternalLogin {
  readonly provider: ExternalProviderKey
  readonly displayName: string
  /** The external account's address when it was connected. */
  readonly accountName: string | null
}

export interface AccountExternalLogins {
  /** False for an account created through a provider that has not set a password yet. */
  readonly hasPassword: boolean
  readonly logins: readonly ExternalLogin[]
  /** Providers that are on and not connected yet. */
  readonly available: readonly ExternalProviderInfo[]
}

export interface Session {
  readonly buildVersion: string | null
  readonly isAuthenticated: boolean
  readonly user: SessionUser | null
  readonly passwordPolicy: PasswordPolicy
  readonly registration: RegistrationInfo
  /** Which legal documents are published (to link them). */
  readonly legal: LegalInfo
  readonly features: SessionFeatures
}

export interface AccountProfile extends UserDetails {
  readonly id: string
  readonly email: string
  readonly displayName: string
  readonly emailConfirmed: boolean
  readonly createdAtUtc: string
  readonly updatedAtUtc: string | null
  readonly roles: readonly string[]
  readonly language: string | null
  readonly avatarUpdatedAtUtc: string | null
  /** The address a change was asked for, until the link sent to it is opened. */
  readonly pendingEmail: string | null
}

/** Personal, work and address details, shared by every request that creates or edits an account. */
export interface UserDetails {
  readonly firstName: string
  readonly lastName: string
  readonly phoneNumber: string | null
  readonly jobTitle: string | null
  readonly company: string | null
  readonly department: string | null
  readonly addressLine: string | null
  readonly city: string | null
  readonly postalCode: string | null
  readonly country: string | null
}

export type UpdateProfileRequest = UserDetails

export interface ChangePasswordRequest {
  readonly currentPassword: string
  readonly newPassword: string
}

/** Asks to sign in with another address; the password is needed when the account has one. */
export interface ChangeEmailRequest {
  readonly newEmail: string
  readonly currentPassword?: string
}

/** The outcome of opening the link sent to the new address. */
export interface EmailChangeConfirmed {
  readonly email: string
  /** The link was opened in that account's own session, which stays signed in. */
  readonly signedIn: boolean
}

export interface AntiforgeryToken {
  readonly requestToken: string
  readonly headerName: string
}

// ---------------------------------------------------------------------------
// User administration.
// ---------------------------------------------------------------------------

export interface UserSummary extends UserDetails {
  readonly id: string
  readonly email: string
  readonly displayName: string
  readonly emailConfirmed: boolean
  readonly isLockedOut: boolean
  readonly isSuspended: boolean
  readonly lockoutEndUtc: string | null
  readonly createdAtUtc: string
  readonly isAdministrator: boolean
  readonly avatarUpdatedAtUtc: string | null
  /** The last portal sign-in with a password; null if the account never signed in. */
  readonly lastSignInAtUtc: string | null
  /** Whether the account has an authenticator app enrolled. */
  readonly twoFactorEnabled: boolean
  /** Self-registered and waiting for an administrator; it cannot sign in until approved. */
  readonly pendingApproval: boolean
  /** How the account came to exist. */
  readonly origin: AccountOrigin
  /** When the account will be deleted at its owner's request; null when no deletion is scheduled. */
  readonly deletionScheduledAtUtc: string | null
  /** How many passkeys the account has (counted in lists only). */
  readonly passkeyCount: number
}

export type AccountOrigin = 'created' | 'registered' | 'invited' | 'provisioned' | 'external'

export interface PagedResult<T> {
  readonly items: readonly T[]
  readonly page: number
  readonly pageSize: number
  readonly totalCount: number
  readonly totalPages: number
  readonly hasPrevious: boolean
  readonly hasNext: boolean
}

export interface CreateUserRequest extends UserDetails {
  readonly email: string
  readonly password: string
  /** Only an administrator may set it; the server refuses it otherwise. */
  readonly isAdministrator: boolean
}

export interface UpdateUserRequest extends UserDetails {
  readonly isAdministrator: boolean
}
// ---------------------------------------------------------------------------
// Applications, groups and access.
// ---------------------------------------------------------------------------

export type ApplicationStatus = 'pending' | 'active' | 'disabled'

export interface ApplicationSummary {
  readonly id: string
  readonly clientId: string
  readonly displayName: string
  readonly description: string | null
  readonly baseUrl: string
  readonly redirectUris: readonly string[]
  readonly postLogoutRedirectUris: readonly string[]
  readonly status: ApplicationStatus
  readonly source: 'manual' | 'announced'
  readonly version: string | null
  readonly announcedRedirectUris: readonly string[]
  readonly announcedPostLogoutRedirectUris: readonly string[]
  readonly hasManifestChanges: boolean
  readonly createdAtUtc: string
  readonly updatedAtUtc: string | null
  readonly lastSeenAtUtc: string | null
  readonly userCount: number
  readonly groupCount: number
  /** The roles the application understands, assigned on grants and sent as `role` claims. */
  readonly roles: readonly ApplicationRole[]
  /** Which of a user's groups the application receives in the `groups` claim. */
  readonly groupClaims: GroupClaimMode
  /** What the application's backend may do with a token of its own (client credentials); empty for nothing. */
  readonly apiScopes: readonly ApplicationApiScope[]
  /** Users who cannot open it see it in their catalog and may ask for it. */
  readonly allowAccessRequests: boolean
  readonly accessRequestApproverGroupId: string | null
  /** Whether tokens name the organization the user signs in for. */
  readonly organizations: OrganizationMode
  /** `confidential` (server application with a secret) or `public` (SPA or mobile app, PKCE only). */
  readonly clientType: ApplicationClientType
  /** Where the portal posts logout tokens when a user signs out; null for none. */
  readonly backChannelLogoutUri: string | null
  readonly announcedBackChannelLogoutUri: string | null
  readonly announcedBackChannelLogoutRemoval: boolean
  /** Where the portal posts the events the application subscribed to; null for none. */
  readonly webhookUrl: string | null
  readonly webhookEvents: readonly string[] | null
  readonly hasWebhookSecret: boolean
  /** Users are asked to agree to what the application receives before its first sign-in. */
  readonly requireConsent: boolean
  /** The application may sign people in with the device flow (a tool shows a code, the person approves it). */
  readonly allowDeviceFlow: boolean
  readonly apiAudience: string | null
  readonly requireMultiFactor: boolean
  readonly useSessionLogout: boolean
}

export type ApplicationClientType = 'confidential' | 'public'

export type GroupClaimMode = 'none' | 'granted' | 'all'

export type OrganizationMode = 'none' | 'optional' | 'required'

export type ApplicationApiScope = 'portal.users.read' | 'portal.access.manage' | 'portal.users.create'

/** A role an application understands. The key is what the application checks. */
export interface ApplicationRole {
  readonly key: string
  readonly displayName: string | null
  readonly description: string | null
}

/** Returned when a client secret is issued. The secret cannot be read again afterwards. */
export interface ApplicationSecret {
  readonly application: ApplicationSummary
  /** Null for a public client, which has none. */
  readonly clientSecret: string | null
  /** After a replacement with an overlap: until when the replaced secret still works. */
  readonly previousSecretValidUntilUtc?: string | null
}

/** An application the signed-in user let sign them in. */
export interface AuthorizedApplication {
  readonly clientId: string
  readonly displayName: string
  readonly baseUrl: string | null
  readonly scopes: readonly string[]
  readonly authorizedAtUtc: string | null
}

export interface UpdateApplicationRequest {
  readonly displayName: string
  readonly description: string | null
  readonly baseUrl: string
  readonly redirectUris: readonly string[]
  readonly postLogoutRedirectUris: readonly string[]
  /** The complete list of roles; a role left out is removed with its assignments. */
  readonly roles: readonly ApplicationRole[]
  readonly groupClaims: GroupClaimMode
  /** The complete list of application API scopes. */
  readonly apiScopes: readonly ApplicationApiScope[]
  readonly allowAccessRequests: boolean
  readonly accessRequestApprovers?: { readonly groupId: string | null }
  readonly organizations: OrganizationMode
  readonly backChannelLogoutUri: string | null
  readonly webhookUrl: string | null
  readonly webhookEvents: readonly string[]
  readonly requireConsent: boolean
  readonly allowDeviceFlow: boolean
  readonly apiAudience?: string
  readonly requireMultiFactor?: boolean
  readonly useSessionLogout?: boolean
}

export interface CreateApplicationRequest extends UpdateApplicationRequest {
  readonly clientId: string
  readonly clientType: ApplicationClientType
}

export interface UserReference {
  readonly id: string
  readonly email: string
  readonly displayName: string
  /** False when the account no longer exists. */
  readonly isKnown: boolean
}

export interface ApplicationReference {
  readonly id: string
  readonly clientId: string
  readonly displayName: string
  readonly status: ApplicationStatus
}

export interface GroupReference {
  readonly id: string
  readonly name: string
}

export interface GroupSummary {
  readonly id: string
  readonly name: string
  readonly description: string | null
  readonly memberCount: number
  readonly applicationCount: number
  readonly createdAtUtc: string
}

export interface GroupDetail {
  readonly id: string
  readonly name: string
  readonly description: string | null
  readonly members: readonly UserReference[]
  readonly applications: readonly ApplicationReference[]
  /** Keys of the portal pages granted to the group. */
  readonly pages: readonly string[]
  readonly createdAtUtc: string
  /** Groups inside this one: their members get what this group is given. */
  readonly subgroups: readonly GroupReference[] | null
  /** Groups this one is inside. */
  readonly parentGroups: readonly GroupReference[] | null
  /** When temporary memberships end, by user id. */
  readonly memberExpiries: Readonly<Record<string, string>> | null
}

export interface SaveGroupRequest {
  readonly name: string
  readonly description: string | null
}

export interface AccessTreeGroup {
  readonly id: string
  readonly name: string
  readonly members: readonly UserReference[]
  /** Role keys that come with the group's grant. */
  readonly roles: readonly string[]
}

/** A user granted an application directly, with the roles of that grant. */
export interface AccessTreeUser extends UserReference {
  readonly roles: readonly string[]
}

export interface AccessTreeApplication {
  readonly id: string
  readonly clientId: string
  readonly displayName: string
  readonly status: ApplicationStatus
  readonly lastSeenAtUtc: string | null
  readonly groups: readonly AccessTreeGroup[]
  readonly users: readonly AccessTreeUser[]
  readonly roles: readonly ApplicationRole[]
}

export interface AccessTree {
  readonly applications: readonly AccessTreeApplication[]
}

export interface UserApplicationAccess {
  readonly applicationId: string
  readonly clientId: string
  readonly displayName: string
  readonly status: ApplicationStatus
  readonly direct: boolean
  readonly viaGroups: readonly GroupReference[]
  /** The user's roles in the application, from every grant together. */
  readonly roles: readonly string[]
  readonly sources: readonly UserAccessSource[]
  readonly outcome: 'granted' | 'inactive' | 'expired' | 'organization_required' | 'organization_choice'
  readonly organizations: readonly string[]
  readonly organizationRequiresMultiFactor: boolean
  readonly roleCatalog: readonly ApplicationRole[]
}

export interface UserAccessSource {
  readonly groupPath: readonly GroupReference[]
  readonly expiresAtUtc: string | null
  readonly active: boolean
}

export interface UserAccess {
  readonly userId: string
  readonly groups: readonly GroupReference[]
  readonly applications: readonly UserApplicationAccess[]
}

export interface ApplicationCatalogItem {
  readonly id: string
  readonly clientId: string
  readonly displayName: string
  readonly description: string | null
  readonly baseUrl: string | null
  readonly outcome: UserApplicationAccess['outcome'] | 'mfa_required' | 'impersonation' | null
  readonly expiresAtUtc: string | null
  readonly canRequest: boolean
  readonly renewableUntilUtc: string | null
  readonly latestRequest: MyAccessRequest | null
  readonly iconUrl?: string | null
}

/** A page of the portal that can be granted to groups. Labels are translation keys. */
export interface PortalPage {
  readonly key: string
  readonly labelKey: string
  readonly areaKey: string
}

export interface PageGrant {
  readonly pageKey: string
  readonly groupId: string
}

/** Grantable pages × groups, and which group may open which page. */
export interface PagePermissionMatrix {
  readonly pages: readonly PortalPage[]
  readonly groups: readonly GroupReference[]
  readonly grants: readonly PageGrant[]
}

// ---------------------------------------------------------------------------
// Audit log.
// ---------------------------------------------------------------------------

export type AuditOutcome = 'success' | 'failure'

/** An account, application or other subject named in an audit entry, as it was at the time. */
export interface AuditSubject {
  readonly type: string
  readonly id: string
  readonly label: string | null
}

export interface AuditEntry {
  readonly id: string
  readonly occurredAtUtc: string
  /** Dotted action code, translated as `audit.action.<code>`. */
  readonly action: string
  readonly outcome: AuditOutcome
  readonly actor: AuditSubject | null
  /** The account the actor was acting as, in an administrator's support session. */
  readonly onBehalfOf: AuditSubject | null
  readonly target: AuditSubject | null
  readonly details: Readonly<Record<string, string | null>>
  readonly ipAddress: string | null
  readonly userAgent: string | null
  readonly correlationId: string | null
}

export interface AuditFilter {
  readonly search?: string
  readonly category?: string
  readonly outcome?: string
  /** Only entries where this id is the actor or the target. */
  readonly subject?: string
  readonly from?: string
  readonly to?: string
}

// ---------------------------------------------------------------------------
// Two-factor authentication (authenticator app) and the portal's security settings.
// ---------------------------------------------------------------------------

export interface TwoFactorStatus {
  /** Whether the portal offers two-factor authentication (an administrator's setting). */
  readonly available: boolean
  /** Whether this account has an authenticator app enrolled. */
  readonly enabled: boolean
  readonly recoveryCodesLeft: number
}

export interface TwoFactorSetup {
  /** The key in groups of four, for typing into the app. */
  readonly sharedKey: string
  /** The same key as an otpauth URI, rendered as a QR code. */
  readonly authenticatorUri: string
}

export interface RecoveryCodes {
  readonly codes: readonly string[]
}

export interface TwoFactorLoginRequest {
  readonly code: string
  readonly useRecoveryCode: boolean
  readonly rememberMe: boolean
  readonly rememberBrowser: boolean
}

export type TwoFactorRequirement = 'none' | 'administrators' | 'everyone'

export interface SecuritySettings {
  readonly twoFactorEnabled: boolean
  readonly twoFactorIssuer: string
  readonly updatedAtUtc: string | null
  readonly personalAccessTokensEnabled: boolean
  readonly passkeysEnabled: boolean
  readonly twoFactorRequirement: TwoFactorRequirement
  /** Minutes without activity after which a session ends (0: never). */
  readonly idleTimeoutMinutes: number
}

export interface UpdateSecuritySettingsRequest {
  readonly twoFactorEnabled: boolean
  readonly twoFactorIssuer: string
  readonly personalAccessTokensEnabled: boolean
  readonly passkeysEnabled: boolean
  readonly twoFactorRequirement: TwoFactorRequirement
  readonly idleTimeoutMinutes: number
}

/** Which notifications are also emailed. */
export type NotificationEmail = 'security' | 'instant' | 'daily' | 'off'

export interface NotificationPreferences {
  readonly email: NotificationEmail
  /** Whether the portal can send email at all. */
  readonly emailAvailable: boolean
}

/** One sign-in to the portal on one browser. */
export interface SessionInfo {
  readonly id: string
  readonly createdAtUtc: string
  readonly lastSeenAtUtc: string
  readonly expiresAtUtc: string | null
  readonly endedAtUtc: string | null
  readonly endReason: 'signed_out' | 'revoked' | 'idle' | 'expired' | null
  readonly ipAddress: string | null
  /** "Firefox on Windows". */
  readonly device: string | null
  readonly methods: readonly string[]
  /** The session this page is using. */
  readonly current: boolean
  readonly supportSession: boolean
  readonly persistent: boolean
}

export interface AccountSessions {
  readonly active: readonly SessionInfo[]
  /** Sessions that ended recently: the account's sign-in history. */
  readonly recent: readonly SessionInfo[]
}

/** One passkey of the signed-in account. */
export interface Passkey {
  /** The credential id, base64url. */
  readonly id: string
  readonly name: string
  readonly createdAtUtc: string
  /** Synced by a password manager or the device's keychain. */
  readonly backedUp: boolean
}

// ---------------------------------------------------------------------------
// Notifications.
// ---------------------------------------------------------------------------

/** One notification. Its text is `notification.<type>.title` / `.body`, filled with `parameters`. */
export interface PortalNotification {
  readonly id: string
  readonly type: string
  readonly parameters: Readonly<Record<string, string | null>>
  /** A local path of the portal to open, or null. */
  readonly link: string | null
  readonly createdAtUtc: string
  readonly readAtUtc: string | null
}

export interface NotificationPage {
  readonly items: readonly PortalNotification[]
  readonly page: number
  readonly pageSize: number
  readonly totalCount: number
  readonly totalPages: number
  readonly hasPrevious: boolean
  readonly hasNext: boolean
  /** Unread notifications in total, whatever the filter. */
  readonly unreadCount: number
}

export interface NotificationCount {
  readonly unreadCount: number
  readonly latestAtUtc: string | null
}

// ---------------------------------------------------------------------------
// Access requests.
// ---------------------------------------------------------------------------

export type AccessRequestStatus = 'pending' | 'approved' | 'rejected' | 'cancelled'

/** One of the signed-in user's own requests. */
export interface MyAccessRequest {
  readonly id: string
  readonly applicationId: string
  readonly applicationName: string
  readonly reason: string | null
  readonly status: AccessRequestStatus
  readonly createdAtUtc: string
  readonly decidedAtUtc: string | null
  readonly decisionNote: string | null
  readonly grantedUntilUtc: string | null
  readonly renewalOfExpiresAtUtc: string | null
}

/** An application the user cannot open but may ask for, with their latest request. */
export interface RequestableApplication {
  readonly id: string
  readonly clientId: string
  readonly displayName: string
  readonly description: string | null
  readonly latestRequest: MyAccessRequest | null
}

/** A request as reviewers see it. */
export interface AccessRequest {
  readonly id: string
  readonly application: ApplicationReference
  readonly user: UserReference
  readonly reason: string | null
  readonly status: AccessRequestStatus
  readonly createdAtUtc: string
  readonly decidedAtUtc: string | null
  readonly decidedBy: UserReference | null
  readonly decisionNote: string | null
  readonly grantedUntilUtc: string | null
  readonly renewalOfExpiresAtUtc: string | null
  /** Role keys the approval granted. */
  readonly roles: readonly string[]
  /** The roles the application defines, to choose from when approving. */
  readonly applicationRoles: readonly ApplicationRole[]
  /** The user can open the application already (granted some other way meanwhile). */
  readonly hasAccess: boolean
}

export interface AccessRequestPage {
  readonly items: readonly AccessRequest[]
  readonly page: number
  readonly pageSize: number
  readonly totalCount: number
  readonly pendingCount: number
}

// ---------------------------------------------------------------------------
// Organizations.
// ---------------------------------------------------------------------------

export type OrganizationRole = 'member' | 'admin'

export interface OrganizationSummary {
  readonly id: string
  readonly name: string
  readonly slug: string
  readonly description: string | null
  readonly memberCount: number
  readonly createdAtUtc: string
}

export interface OrganizationMember extends UserReference {
  readonly role: OrganizationRole
  readonly addedAtUtc: string
  /** The roles the member holds in the organization's applications, within this organization only. */
  readonly applicationRoles: readonly { readonly applicationId: string; readonly roles: readonly string[] }[]
}

/** An email domain an organization claims. */
export interface OrganizationDomain {
  readonly id: string
  readonly domain: string
  readonly verified: boolean
  readonly verifiedAtUtc: string | null
  readonly verifiedBy: 'dns' | 'administrator' | null
  /** The TXT record to publish at the domain to verify it. */
  readonly recordValue: string
  readonly autoJoin: boolean
  readonly autoJoinRole: OrganizationRole
}

/** An application that works per organization and defines roles. */
export interface OrganizationApplication {
  readonly id: string
  readonly displayName: string
  readonly roles: readonly ApplicationRole[]
}

export interface OrganizationDetail {
  readonly id: string
  readonly name: string
  readonly slug: string
  readonly description: string | null
  readonly members: readonly OrganizationMember[]
  readonly createdAtUtc: string
  readonly updatedAtUtc: string | null
  /** Members sign in to the organization's applications with two factors only. */
  readonly requireMultiFactor: boolean
  readonly domains: readonly OrganizationDomain[]
  readonly applications: readonly OrganizationApplication[]
}

/** An organization a user belongs to, as applications are told about it. */
export interface OrganizationMembership {
  readonly id: string
  readonly slug: string
  readonly name: string
  readonly role: OrganizationRole
}

// ---------------------------------------------------------------------------
// Registration and invitations.
// ---------------------------------------------------------------------------

export type RegistrationMode = 'disabled' | 'open' | 'approval'

export interface RegistrationSettings {
  readonly mode: RegistrationMode
  readonly allowedDomains: readonly string[]
  readonly requireEmailConfirmation: boolean
  readonly invitationLifetimeDays: number
  /** Whether the portal can send email (confirmations, invitations). */
  readonly emailDeliveryAvailable: boolean
  readonly updatedAtUtc: string | null
}

export type ExternalSignUpMode = 'disabled' | 'open' | 'approval'

/** One external sign-in provider as the settings screen shows it; the client secret is never sent back. */
export interface ExternalProviderSettings {
  readonly key: ExternalProviderKey
  readonly displayName: string
  readonly enabled: boolean
  readonly clientId: string | null
  readonly hasClientSecret: boolean
  /** Microsoft only: organizations, common, consumers, or one directory. */
  readonly tenant: string | null
  readonly signUp: ExternalSignUpMode
  readonly allowedDomains: readonly string[]
  /** Appended to the portal's address, the redirect URI to register at the provider. */
  readonly callbackPath: string
  readonly updatedAtUtc: string | null
}

export interface UpdateExternalProviderRequest {
  readonly enabled: boolean
  readonly clientId: string | null
  /** A new secret; omitted keeps the stored one. */
  readonly clientSecret?: string
  readonly tenant: string | null
  readonly signUp: ExternalSignUpMode
  readonly allowedDomains: readonly string[]
}

export interface UpdateRegistrationSettingsRequest {
  readonly mode: RegistrationMode
  readonly allowedDomains: readonly string[]
  readonly requireEmailConfirmation: boolean
  readonly invitationLifetimeDays: number
}

export interface RegisterRequest {
  readonly email: string
  readonly password: string
  readonly firstName: string
  readonly lastName: string
  /** The versions in force of the privacy notice and terms the person accepted. */
  readonly acceptedLegalDocumentIds: readonly string[]
}

export type RegistrationOutcome = 'signed_in' | 'confirmation_sent' | 'approval_pending' | 'confirmed'

export interface RegistrationResult {
  readonly outcome: RegistrationOutcome
}

export type InvitationStatus = 'pending' | 'accepted' | 'revoked' | 'expired'

export interface Invitation {
  readonly id: string
  readonly email: string
  readonly firstName: string | null
  readonly lastName: string | null
  readonly message: string | null
  readonly status: InvitationStatus
  readonly invitedById: string
  readonly invitedByName: string | null
  readonly createdAtUtc: string
  readonly expiresAtUtc: string
  readonly lastSentAtUtc: string
  readonly acceptedAtUtc: string | null
  readonly acceptedUserId: string | null
  readonly groupIds: readonly string[]
  readonly organizationIds: readonly string[]
}

/** An invitation just issued, with its link (shown once: the portal keeps no copy of the token). */
export interface InvitationIssued {
  readonly invitation: Invitation
  readonly link: string
  readonly emailSent: boolean
}

export interface CreateInvitationRequest {
  readonly email: string
  readonly firstName: string | null
  readonly lastName: string | null
  readonly message: string | null
  readonly groupIds: readonly string[]
  readonly organizationIds: readonly string[]
}

export interface InvitationPreview {
  readonly email: string
  readonly firstName: string | null
  readonly lastName: string | null
  readonly invitedByName: string | null
  readonly message: string | null
  readonly expiresAtUtc: string
}

// ---------------------------------------------------------------------------
// Statistics.
// ---------------------------------------------------------------------------

export interface ActivityTotals {
  readonly signIns: number
  readonly failedSignIns: number
  readonly applicationSignIns: number
  readonly activeUsers: number
}

export interface DailyActivity extends ActivityTotals {
  /** `yyyy-mm-dd`, a day of the requested time zone. */
  readonly date: string
}

export interface ApplicationUsage {
  readonly clientId: string
  readonly name: string | null
  readonly signIns: number
  readonly users: number
}

export interface CountedValue {
  readonly value: string
  readonly count: number
  readonly lastAtUtc: string
}

export interface ActivityStatistics {
  readonly from: string
  readonly to: string
  readonly timeZone: string
  readonly current: ActivityTotals
  readonly previous: ActivityTotals
  readonly days: readonly DailyActivity[]
  readonly topApplications: readonly ApplicationUsage[]
  readonly failureReasons: readonly CountedValue[]
  readonly topFailedAccounts: readonly CountedValue[]
  readonly topFailedAddresses: readonly CountedValue[]
  /** False when the audit retention removed part of the period (or of the one before). */
  readonly isComplete: boolean
}

export interface UserStatistics {
  readonly total: number
  readonly administrators: number
  readonly locked: number
  readonly pendingApproval: number
  readonly twoFactorEnabled: number
  readonly newInPeriod: number
  readonly signedInInPeriod: number
  readonly neverSignedIn: number
  readonly pendingInvitations: number
}

export interface AccessStatistics {
  readonly applications: number
  readonly activeApplications: number
  readonly pendingApplications: number
  readonly disabledApplications: number
  readonly groups: number
  readonly organizations: number
  readonly userGrants: number
  readonly groupGrants: number
  readonly pendingAccessRequests: number
}

export interface PortalStatistics {
  readonly activity: ActivityStatistics
  readonly users: UserStatistics
  readonly access: AccessStatistics
}

// ---------------------------------------------------------------------------
// Announcements
// ---------------------------------------------------------------------------

export type AnnouncementSeverity = 'info' | 'warning' | 'maintenance'
export type AnnouncementAudience = 'everyone' | 'signed_in'

/** An announcement showing now, in the reader's language. */
export interface ActiveAnnouncement {
  id: string
  severity: AnnouncementSeverity
  title: string
  body: string | null
  dismissible: boolean
  endsAtUtc: string | null
  /** Changes on every edit, so a reader who hid it sees the new text. */
  version: string
}

export interface AnnouncementText {
  language: string
  title: string
  body: string | null
}

export interface Announcement {
  id: string
  severity: AnnouncementSeverity
  audience: AnnouncementAudience
  startsAtUtc: string | null
  endsAtUtc: string | null
  dismissible: boolean
  texts: AnnouncementText[]
  status: 'scheduled' | 'active' | 'ended'
  createdAtUtc: string
  updatedAtUtc: string | null
}

export interface SaveAnnouncement {
  severity: AnnouncementSeverity
  audience: AnnouncementAudience
  startsAtUtc: string | null
  endsAtUtc: string | null
  dismissible: boolean
  texts: AnnouncementText[]
}

// ---------------------------------------------------------------------------
// Privacy notice and terms of use
// ---------------------------------------------------------------------------

export type LegalDocumentKind = 'privacy' | 'terms'

export interface LegalInfo {
  readonly privacy: boolean
  readonly terms: boolean
}

export interface PendingLegalDocument {
  readonly id: string
  readonly kind: LegalDocumentKind
  readonly version: number
  readonly title: string
}

/** The version in force, in the reader's language. `body` is Markdown. */
export interface PublishedLegalDocument {
  readonly id: string
  readonly kind: LegalDocumentKind
  readonly version: number
  readonly language: string
  readonly title: string
  readonly body: string
  readonly requiresAcceptance: boolean
  readonly publishedAtUtc: string
}

export interface LegalDocumentText {
  language: string
  title: string
  body: string
}

export interface LegalDocument {
  readonly id: string
  readonly kind: LegalDocumentKind
  readonly version: number
  readonly status: 'draft' | 'published' | 'superseded'
  readonly requiresAcceptance: boolean
  readonly texts: readonly LegalDocumentText[]
  readonly createdAtUtc: string
  readonly updatedAtUtc: string | null
  readonly publishedAtUtc: string | null
  readonly acceptanceCount: number
}

export interface SaveLegalDocument {
  requiresAcceptance: boolean
  texts: LegalDocumentText[]
}

// ---------------------------------------------------------------------------
// Privacy rights
// ---------------------------------------------------------------------------

export interface AccountDeletion {
  readonly requestedAtUtc: string
  readonly scheduledAtUtc: string
}

export interface PrivacySettings {
  readonly selfDeletionEnabled: boolean
  readonly deletionGraceDays: number
  readonly updatedAtUtc: string | null
}

// ---------------------------------------------------------------------------
// User import, export and bulk actions
// ---------------------------------------------------------------------------

export interface UserImportRow {
  readonly row: number
  readonly email: string
  readonly outcome: 'invited' | 'updated' | 'skipped' | 'error'
  readonly errorCode: string | null
}

export interface UserImportResult {
  readonly dryRun: boolean
  readonly invited: number
  readonly updated: number
  readonly skipped: number
  readonly failed: number
  readonly rows: readonly UserImportRow[]
}

export type UserBulkAction = 'approve' | 'add_to_group' | 'remove_from_group' | 'sign_out' | 'delete'

export interface UserBulkResult {
  readonly userId: string
  readonly succeeded: boolean
  readonly errorCode: string | null
}

// ---------------------------------------------------------------------------
// Personal access tokens
// ---------------------------------------------------------------------------

export type PersonalAccessTokenScope = 'read' | 'write'

export interface PersonalAccessToken {
  readonly id: string
  readonly name: string
  /** The beginning of the token, to recognise it. */
  readonly prefix: string
  readonly scopes: readonly PersonalAccessTokenScope[]
  readonly status: 'active' | 'expired' | 'revoked'
  readonly createdAtUtc: string
  readonly expiresAtUtc: string
  readonly lastUsedAtUtc: string | null
  readonly revokedAtUtc: string | null
}

export interface CreatedPersonalAccessToken {
  readonly token: PersonalAccessToken
  /** The token itself: shown once. */
  readonly value: string
}

export type MailSecurity = 'auto' | 'starttls' | 'ssl' | 'none'

/** The SMTP server the portal sends email with. The password is never returned, only whether one is stored. */
export interface MailSettings {
  readonly host: string | null
  readonly port: number
  readonly security: MailSecurity
  readonly username: string | null
  readonly hasPassword: boolean
  readonly fromAddress: string | null
  readonly fromName: string | null
  /** `portal`: these settings are in use; `configuration`: the configuration file's server is; `none`: email is off. */
  readonly source: 'portal' | 'configuration' | 'none'
  readonly updatedAtUtc: string | null
}

export interface MailServerRequest {
  readonly host: string
  readonly port: number
  readonly security: MailSecurity
  readonly username: string
  /** Empty keeps the stored password. */
  readonly password: string
  readonly clearPassword: boolean
  readonly fromAddress: string
  readonly fromName: string
}

export interface MailTestResult {
  readonly delivered: boolean
  readonly error: string | null
}

export type OutboxStatus = 'pending' | 'delivered' | 'failed'

export interface OutboxMessage {
  readonly id: string
  readonly type: string
  readonly description: string | null
  readonly status: OutboxStatus
  readonly attempts: number
  readonly createdAtUtc: string
  readonly availableAtUtc: string
  readonly lastAttemptAtUtc: string | null
  readonly deliveredAtUtc: string | null
  readonly lastError: string | null
}

export interface OutboxPage {
  readonly summary: {
    readonly pending: number
    readonly failed: number
    readonly deliveredLastDay: number
    readonly oldestPendingAtUtc: string | null
  }
  readonly items: readonly OutboxMessage[]
  readonly total: number
}
