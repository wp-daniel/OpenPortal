import { api, withQuery } from './client'
import type {
  AccessTree,
  ApplicationCatalogItem,
  ApplicationSecret,
  ApplicationSummary,
  CreateApplicationRequest,
  GroupDetail,
  GroupSummary,
  PagePermissionMatrix,
  SaveGroupRequest,
  UpdateApplicationRequest,
  UserAccess,
} from './types'

/** Applications that sign in through the portal (administrators and holders of the matching page). */
export const applicationsApi = {
  list: (signal?: AbortSignal) => api.get<ApplicationSummary[]>('/api/admin/applications', signal),

  create: (body: CreateApplicationRequest) => api.post<ApplicationSecret>('/api/admin/applications', body),

  update: (id: string, body: UpdateApplicationRequest) =>
    api.put<ApplicationSummary>(`/api/admin/applications/${id}`, body),

  approve: (id: string) => api.post<ApplicationSecret>(`/api/admin/applications/${id}/approve`, {}),

  /** A new client secret; the old one keeps working for `keepPreviousHours` (0: stops at once). */
  regenerateSecret: (id: string, keepPreviousHours = 0) =>
    api.post<ApplicationSecret>(`/api/admin/applications/${id}/secret`, { keepPreviousHours }),

  /** A new webhook signing secret (`whsec_…`), shown once. */
  generateWebhookSecret: (id: string) => api.post<{ secret: string }>(`/api/admin/applications/${id}/webhook/secret`, {}),

  /** Queues a `webhook.test` event; the delivery shows in the delivery queue. */
  testWebhook: (id: string) => api.post<void>(`/api/admin/applications/${id}/webhook/test`, {}),

  applyManifest: (id: string) => api.post<ApplicationSummary>(`/api/admin/applications/${id}/apply-manifest`, {}),

  disable: (id: string) => api.post<ApplicationSummary>(`/api/admin/applications/${id}/disable`, {}),

  enable: (id: string) => api.post<ApplicationSummary>(`/api/admin/applications/${id}/enable`, {}),

  remove: (id: string) => api.delete<void>(`/api/admin/applications/${id}`),
}

/** User groups (administrators and holders of the matching page). */
export const groupsApi = {
  list: (signal?: AbortSignal) => api.get<GroupSummary[]>('/api/admin/groups', signal),

  /** Groups whose name matches, a page at a time. */
  slice: (params: { search?: string; skip: number; take: number }, signal?: AbortSignal) =>
    api.getSlice<GroupSummary>(withQuery('/api/admin/groups', params), signal),

  get: (id: string, signal?: AbortSignal) => api.get<GroupDetail>(`/api/admin/groups/${id}`, signal),

  create: (body: SaveGroupRequest) => api.post<GroupDetail>('/api/admin/groups', body),

  update: (id: string, body: SaveGroupRequest) => api.put<GroupDetail>(`/api/admin/groups/${id}`, body),

  remove: (id: string) => api.delete<void>(`/api/admin/groups/${id}`),

  addMember: (id: string, userId: string, expiresAtUtc: string | null = null) =>
    api.put<GroupDetail>(`/api/admin/groups/${id}/members/${userId}`, { expiresAtUtc }),
  addSubgroup: (id: string, childId: string) => api.put<GroupDetail>(`/api/admin/groups/${id}/subgroups/${childId}`, {}),
  removeSubgroup: (id: string, childId: string) => api.delete<GroupDetail>(`/api/admin/groups/${id}/subgroups/${childId}`),

  removeMember: (id: string, userId: string) => api.delete<GroupDetail>(`/api/admin/groups/${id}/members/${userId}`),
}

/** Grants: who may open which application (administrators and holders of the access page). Every call is idempotent. */
export const accessApi = {
  tree: (signal?: AbortSignal) => api.get<AccessTree>('/api/admin/access/tree', signal),

  user: (userId: string, signal?: AbortSignal) => api.get<UserAccess>(`/api/admin/access/users/${userId}`, signal),

  mine: (signal?: AbortSignal) => api.get<UserAccess>('/api/account/applications/access', signal),

  /** Without `roles` an existing grant keeps its roles; with them, the grant carries exactly those. */
  grantUser: (applicationId: string, userId: string, roles?: readonly string[], expiresAtUtc?: string | null) =>
    api.put<void>(`/api/admin/access/applications/${applicationId}/users/${userId}`, {
      ...(roles ? { roles } : {}),
      ...(expiresAtUtc ? { expiresAtUtc } : {}),
    }),

  revokeUser: (applicationId: string, userId: string) =>
    api.delete<void>(`/api/admin/access/applications/${applicationId}/users/${userId}`),

  grantGroup: (applicationId: string, groupId: string, roles?: readonly string[], expiresAtUtc?: string | null) =>
    api.put<void>(`/api/admin/access/applications/${applicationId}/groups/${groupId}`, {
      ...(roles ? { roles } : {}),
      ...(expiresAtUtc ? { expiresAtUtc } : {}),
    }),

  revokeGroup: (applicationId: string, groupId: string) =>
    api.delete<void>(`/api/admin/access/applications/${applicationId}/groups/${groupId}`),
}

/** Which groups may open which portal pages (administrators only). Every call is idempotent. */
export const pagePermissionsApi = {
  matrix: (signal?: AbortSignal) => api.get<PagePermissionMatrix>('/api/admin/page-permissions', signal),

  grant: (pageKey: string, groupId: string) =>
    api.put<void>(`/api/admin/page-permissions/${encodeURIComponent(pageKey)}/groups/${groupId}`, {}),

  revoke: (pageKey: string, groupId: string) =>
    api.delete<void>(`/api/admin/page-permissions/${encodeURIComponent(pageKey)}/groups/${groupId}`),

  /** Replaces every page of the group in one change (a whole area at once). */
  setGroupPages: (groupId: string, pages: readonly string[]) =>
    api.put<void>(`/api/admin/page-permissions/groups/${groupId}`, { pages }),
}

/** The signed-in user's own applications. */
export const launchpadApi = {
  catalog: (signal?: AbortSignal) => api.get<ApplicationCatalogItem[]>('/api/account/applications/catalog', signal),
}

/** Query keys, shared so a change in one page refreshes the others. */
export const accessKeys = {
  applications: ['admin-applications'] as const,
  groups: ['admin-groups'] as const,
  group: (id: string) => ['admin-groups', id] as const,
  tree: ['admin-access-tree'] as const,
  user: (userId: string) => ['admin-access-user', userId] as const,
  mine: ['my-effective-access'] as const,
  launchpad: ['launchpad'] as const,
  pagePermissions: ['admin-page-permissions'] as const,
}
