import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, Fingerprint, Headset, History, KeyRound, KeySquare, Link2, Mail, MonitorSmartphone, Upload, Loader2, MoreHorizontal, Pencil, Plus, ShieldCheck, ShieldOff, Smartphone, Trash2, UserCheck } from 'lucide-react'
import { useMemo, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { z } from 'zod'
import type { PasswordPolicy, UserSummary } from '@/api/types'
import { invitationKeys } from '@/api/registration'
import { userAdminApi } from '@/api/users'
import { UserAccessSheet } from '@/components/access/UserAccessSheet'
import { AvatarUpload } from '@/components/AvatarUpload'
import { FormField } from '@/components/FormField'
import { ImpersonateDialog, canImpersonate } from '@/components/ImpersonateDialog'
import { UserBulkBar } from '@/components/users/UserBulkBar'
import { UserImportDialog } from '@/components/users/UserImportDialog'
import { UserTokensDialog } from '@/components/users/UserTokensDialog'
import { UserExternalLoginsDialog } from '@/components/users/UserExternalLoginsDialog'
import { UserSessionsDialog } from '@/components/users/UserSessionsDialog'
import { UserEmailDialog } from '@/components/users/UserEmailDialog'
import { PageHeader } from '@/components/PageHeader'
import { Section } from '@/components/Section'
import { ErrorPanel, LoadingState } from '@/components/StatePanels'
import { FilterSelect, TableToolbar } from '@/components/TableToolbar'
import { UserAvatar } from '@/components/UserAvatar'
import { UserDetailsFields } from '@/components/UserDetailsFields'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog'
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Separator } from '@/components/ui/separator'
import { Switch } from '@/components/ui/switch'
import {
  Table,
  TableBody,
  TableCaption,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { useDebounced } from '@/hooks/useDebounced'
import { useSession } from '@/hooks/useSession'
import { notify } from '@/hooks/useToast'
import { formatDate } from '@/i18n/store'
import { useI18n } from '@/i18n/useI18n'
import { useAccessRefresh } from '@/lib/access'
import { describeError, traceIdOf } from '@/lib/errors'
import { reportFormError, serverFieldErrors, zodFieldErrors } from '@/lib/forms'
import { describePasswordPolicy, newPasswordSchema } from '@/lib/passwordPolicy'
import {
  detailsToForm,
  EMPTY_DETAILS,
  formToDetails,
  USER_DETAILS_GROUP_OF,
  userDetailsShape,
  type UserDetailsField,
  type UserDetailsForm,
} from '@/lib/userDetails'

const STATUSES = ['active', 'pending', 'locked', 'suspended', 'unconfirmed', 'inactive', 'deletion'] as const

/**
 * Account management, for administrators and holders of the users page. Whether an account is an
 * administrator is a single flag that only an administrator can set (the server enforces it).
 */
export function AdminUsersPage() {
  const [page, setPage] = useState(1)
  const [search, setSearch] = useState(() => new URLSearchParams(window.location.search).get('search') ?? '')
  const [kind, setKind] = useState('')
  // A link (the dashboard's "needs attention") may open the list already filtered.
  const [searchParams] = useSearchParams()
  const [status, setStatus] = useState(() => {
    const requested = searchParams.get('status') ?? ''
    return (STATUSES as readonly string[]).includes(requested) ? requested : ''
  })
  const [accessUser, setAccessUser] = useState<UserSummary | null>(null)
  const [formOpen, setFormOpen] = useState(false)
  const [editing, setEditing] = useState<UserSummary | null>(null)
  const [deleting, setDeleting] = useState<UserSummary | null>(null)
  const [changingSuspension, setChangingSuspension] = useState<UserSummary | null>(null)
  const [resettingTwoFactor, setResettingTwoFactor] = useState<UserSummary | null>(null)
  const [resettingPasskeys, setResettingPasskeys] = useState<UserSummary | null>(null)
  const [impersonating, setImpersonating] = useState<UserSummary | null>(null)
  const [tokensOf, setTokensOf] = useState<UserSummary | null>(null)
  const [loginsOf, setLoginsOf] = useState<UserSummary | null>(null)
  const [sessionsOf, setSessionsOf] = useState<UserSummary | null>(null)
  const [emailOf, setEmailOf] = useState<UserSummary | null>(null)
  const [importing, setImporting] = useState(false)
  const [selected, setSelected] = useState<readonly string[]>([])
  const queryClient = useQueryClient()
  const refreshAccess = useAccessRefresh()
  // Only an administrator may grant the administrator role or change an administrator (the server enforces it).
  const { session, isAdministrator, canOpen } = useSession()
  const { t } = useI18n()
  const canAudit = canOpen('audit')
  const canEdit = canOpen('users.manage')
  const canInvite = canOpen('users.invite')
  const canExport = canOpen('users.export')
  const canManageSessions = canOpen('users.sessions')
  const canManageCredentials = canOpen('users.credentials')
  const canResetMfa = canOpen('users.mfa')
  const canDelete = canOpen('users.delete')
  const appliedSearch = useDebounced(search.trim())

  const users = useQuery({
    queryKey: ['admin-users', page, appliedSearch, kind, status],
    queryFn: ({ signal }) =>
      userAdminApi.list(
        { page, pageSize: 20, search: appliedSearch, administrator: kind === '' ? undefined : kind === 'administrators', status },
        signal,
      ),
    // Keeps the table on screen while a filter change loads, instead of flashing a skeleton per keystroke.
    placeholderData: (previous) => previous,
  })

  const refresh = () => queryClient.invalidateQueries({ queryKey: ['admin-users'] })

  // Failures are toasted by the global MutationCache handler, so a failed delete is never silent.
  const remove = useMutation({
    mutationFn: (user: UserSummary) => userAdminApi.remove(user.id),
    onSuccess: async (_result, user) => {
      setDeleting(null)
      notify.success(t('users.deleted'), user.email)
      await Promise.all([refresh(), refreshAccess()])
    },
  })

  const approve = useMutation({
    mutationFn: (user: UserSummary) => userAdminApi.approve(user.id),
    onSuccess: async (_result, user) => {
      notify.success(t('users.approved'), user.email)
      await refresh()
    },
  })

  const suspend = useMutation({
    mutationFn: (user: UserSummary) => userAdminApi.setSuspension(user.id, !user.isSuspended),
    onSuccess: async (_result, user) => {
      setChangingSuspension(null)
      notify.success(t(user.isSuspended ? 'users.suspension.reactivated' : 'users.status.suspended'), user.email)
      await Promise.all([refresh(), refreshAccess()])
    },
  })

  const resetTwoFactor = useMutation({
    mutationFn: (user: UserSummary) => userAdminApi.resetTwoFactor(user.id),
    onSuccess: async (_result, user) => {
      setResettingTwoFactor(null)
      notify.success(t('users.twoFactorReset.done'), user.email)
      await refresh()
    },
  })

  const resetPasskeys = useMutation({
    mutationFn: (user: UserSummary) => userAdminApi.resetPasskeys(user.id),
    onSuccess: async (_result, user) => {
      setResettingPasskeys(null)
      notify.success(t('users.passkeysReset.done'), user.email)
      await refresh()
    },
  })

  const filtersActive = search !== '' || kind !== '' || status !== ''

  function changeFilter(apply: () => void) {
    apply()
    setPage(1)
    setSelected([])
  }

  const pageIds = users.data?.items.map((user) => user.id) ?? []
  const selectedOnPage = pageIds.filter((id) => selected.includes(id))
  const toggle = (id: string, checked: boolean) =>
    setSelected((current) => (checked ? [...current, id] : current.filter((entry) => entry !== id)))

  return (
    <div className="space-y-6">
      <PageHeader
        title={t('users.title')}
        description={t('users.description')}
        actions={
          <>
            {canExport && <Button variant="outline" asChild>
              <a
                href={userAdminApi.exportUrl({
                  search: appliedSearch,
                  administrator: kind === '' ? undefined : kind === 'administrators',
                  status,
                })}
                download
              >
                <Download />
                {t('users.export')}
              </a>
            </Button>}
            {canInvite && <Button variant="outline" onClick={() => setImporting(true)}>
              <Upload />
              {t('users.import.open')}
            </Button>}
            {canEdit && <Button
              onClick={() => {
                setEditing(null)
                setFormOpen(true)
              }}
            >
              <Plus />
              {t('users.create.open')}
            </Button>}
          </>
        }
      />

      <Section title={t('users.accounts')}>
        {selected.length > 0 && (
          <UserBulkBar
            selected={selected}
            canManageGroups={canOpen('groups')}
            canApprove={canInvite}
            canSignOut={canManageSessions}
            canExport={canExport}
            canDelete={canDelete}
            onClear={() => setSelected([])}
            onDone={async () => {
              setSelected([])
              await Promise.all([refresh(), refreshAccess()])
            }}
          />
        )}
        <TableToolbar
          search={search}
          onSearchChange={(value) => changeFilter(() => setSearch(value))}
          searchPlaceholder={t('users.searchPlaceholder')}
          filtersActive={filtersActive}
          onReset={() =>
            changeFilter(() => {
              setSearch('')
              setKind('')
              setStatus('')
            })
          }
          resultCount={users.data?.totalCount}
        >
          <FilterSelect
            label={t('users.kind.label')}
            value={kind}
            onChange={(value) => changeFilter(() => setKind(value))}
            options={[
              { value: 'administrators', label: t('users.kind.administrators') },
              { value: 'others', label: t('users.kind.others') },
            ]}
          />
          <FilterSelect
            label={t('common.status')}
            value={status}
            onChange={(value) => changeFilter(() => setStatus(value))}
            options={STATUSES.map((entry) => ({ value: entry, label: t(`users.status.${entry}`) }))}
          />
        </TableToolbar>

        {users.isError && (
          <ErrorPanel
            message={describeError(users.error)}
            traceId={traceIdOf(users.error)}
            onRetry={() => void users.refetch()}
          />
        )}

        {users.isPending && <LoadingState />}

        {users.data && users.data.items.length === 0 && (
          <p className="text-muted-foreground py-6 text-center text-sm">{t('users.noMatch')}</p>
        )}

        {users.data && users.data.items.length > 0 && (
          <>
            <Table>
              <TableCaption className="sr-only">
                {t('users.caption', { page: users.data.page, total: users.data.totalPages })}
              </TableCaption>
              <TableHeader>
                <TableRow>
                  <TableHead className="w-10">
                    <Checkbox
                      aria-label={t('users.bulk.selectPage')}
                      checked={
                        selectedOnPage.length === 0 ? false : selectedOnPage.length === pageIds.length ? true : 'indeterminate'
                      }
                      onCheckedChange={(checked) =>
                        setSelected((current) =>
                          checked === true
                            ? [...new Set([...current, ...pageIds])]
                            : current.filter((id) => !pageIds.includes(id)),
                        )
                      }
                    />
                  </TableHead>
                  <TableHead>{t('common.displayName')}</TableHead>
                  <TableHead className="hidden 2xl:table-cell">{t('common.phone')}</TableHead>
                  <TableHead className="hidden xl:table-cell">{t('common.company')}</TableHead>
                  <TableHead className="hidden lg:table-cell">{t('users.administrator')}</TableHead>
                  <TableHead>{t('common.status')}</TableHead>
                  <TableHead className="hidden md:table-cell">{t('users.lastSignIn')}</TableHead>
                  <TableHead className="text-right">{t('common.actions')}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {users.data.items.map((user) => {
                  const locked = user.isAdministrator && !isAdministrator
                  const self = user.id === session.user?.id

                  return (
                    <TableRow key={user.id} data-state={selected.includes(user.id) ? 'selected' : undefined}>
                      <TableCell>
                        <Checkbox
                          aria-label={t('users.bulk.selectOne', { name: user.displayName })}
                          checked={selected.includes(user.id)}
                          onCheckedChange={(checked) => toggle(user.id, checked === true)}
                        />
                      </TableCell>
                      <TableCell>
                        <div className="flex items-center gap-3">
                          <UserAvatar user={user} />
                          <div className="min-w-0 max-w-64">
                            <div className="truncate font-medium">{user.displayName}</div>
                            <div className="text-muted-foreground truncate font-mono text-xs" title={user.email}>
                              {user.email}
                            </div>
                          </div>
                        </div>
                      </TableCell>
                      <TableCell className="hidden 2xl:table-cell">{user.phoneNumber ?? <span className="text-muted-foreground">—</span>}</TableCell>
                      <TableCell className="hidden xl:table-cell">
                        {user.company || user.jobTitle ? (
                          <>
                            <div>{user.company}</div>
                            {user.jobTitle && <div className="text-muted-foreground text-xs">{user.jobTitle}</div>}
                          </>
                        ) : (
                          <span className="text-muted-foreground">—</span>
                        )}
                      </TableCell>
                      <TableCell className="hidden lg:table-cell">
                        {user.isAdministrator ? (
                          <Badge variant="secondary">
                            <ShieldCheck />
                            {t('users.administrator')}
                          </Badge>
                        ) : (
                          <span className="text-muted-foreground">—</span>
                        )}
                      </TableCell>
                      <TableCell>
                        <div className="flex flex-wrap gap-1">
                          {user.isSuspended ? (
                            <Badge variant="destructive">{t('users.status.suspended')}</Badge>
                          ) : user.pendingApproval ? (
                            <Badge variant="warning">{t('users.pendingApproval')}</Badge>
                          ) : user.isLockedOut ? (
                            <Badge variant="warning">{t('users.lockedOut')}</Badge>
                          ) : user.emailConfirmed ? (
                            <Badge variant="success">{t('users.active')}</Badge>
                          ) : (
                            <Badge variant="warning">{t('users.unconfirmed')}</Badge>
                          )}
                          {user.deletionScheduledAtUtc && (
                            <Badge variant="destructive" title={formatDate(user.deletionScheduledAtUtc, { dateStyle: 'long' })}>
                              {t('users.deletionScheduled', { date: formatDate(user.deletionScheduledAtUtc, { dateStyle: 'medium' }) })}
                            </Badge>
                          )}
                          {user.origin !== 'created' && (
                            <Badge variant="outline" className="font-normal">
                              {t(`users.origin.${user.origin}`)}
                            </Badge>
                          )}
                          {user.twoFactorEnabled && (
                            <Badge variant="outline" title={t('users.twoFactorOn')}>
                              <Smartphone />
                              {t('users.twoFactorBadge')}
                            </Badge>
                          )}
                        </div>
                      </TableCell>
                      <TableCell className="hidden whitespace-nowrap md:table-cell">
                        {user.lastSignInAtUtc ? (
                          formatDate(user.lastSignInAtUtc, { dateStyle: 'medium', timeStyle: 'short' })
                        ) : (
                          <span className="text-muted-foreground">{t('users.neverSignedIn')}</span>
                        )}
                      </TableCell>
                      <TableCell className="text-right">
                        <div className="flex justify-end gap-2">
                          {canInvite && user.pendingApproval && (
                            <Button size="sm" disabled={approve.isPending} onClick={() => approve.mutate(user)}>
                              <UserCheck />
                              {t('users.approve')}
                            </Button>
                          )}
                          {canEdit && <Button
                            variant="ghost"
                            size="sm"
                            aria-label={t('common.edit')}
                            disabled={locked}
                            title={locked ? t('users.administratorOnly') : undefined}
                            onClick={() => {
                              setEditing(user)
                              setFormOpen(true)
                            }}
                          >
                            <Pencil />
                            <span className="hidden sm:inline">{t('common.edit')}</span>
                          </Button>}
                          <DropdownMenu>
                            <DropdownMenuTrigger asChild>
                              <Button variant="ghost" size="sm" aria-label={t('common.actions')} title={t('common.actions')}>
                                <MoreHorizontal />
                              </Button>
                            </DropdownMenuTrigger>
                            <DropdownMenuContent align="end">
                              <DropdownMenuItem onSelect={() => setAccessUser(user)}>
                                <KeyRound />
                                {t('users.access')}
                              </DropdownMenuItem>
                              {canAudit && (
                                <DropdownMenuItem asChild>
                                  <Link to={`/admin/audit?subject=${encodeURIComponent(user.id)}&label=${encodeURIComponent(user.email)}`}>
                                    <History />
                                    {t('users.activity')}
                                  </Link>
                                </DropdownMenuItem>
                              )}
                              {canManageSessions && session.features.personalAccessTokens && (
                                <DropdownMenuItem disabled={locked} onSelect={() => setTokensOf(user)}>
                                  <KeySquare />
                                  {t('tokens.open')}
                                </DropdownMenuItem>
                              )}
                              {canManageCredentials && <DropdownMenuItem
                                disabled={locked}
                                title={locked ? t('users.administratorOnly') : undefined}
                                onSelect={() => setEmailOf(user)}
                              >
                                <Mail />
                                {t('users.emailChange.open')}
                              </DropdownMenuItem>}
                              {canManageSessions && <DropdownMenuItem onSelect={() => setSessionsOf(user)}>
                                <MonitorSmartphone />
                                {t('sessions.open')}
                              </DropdownMenuItem>}
                              {canManageCredentials && <DropdownMenuItem onSelect={() => setLoginsOf(user)}>
                                <Link2 />
                                {t('externalLogins.open')}
                              </DropdownMenuItem>}
                              {isAdministrator && canImpersonate(user, session.user?.id) && (
                                <DropdownMenuItem onSelect={() => setImpersonating(user)}>
                                  <Headset />
                                  {t('impersonation.open')}
                                </DropdownMenuItem>
                              )}
                              {canResetMfa && (user.twoFactorEnabled || user.passkeyCount > 0) && <DropdownMenuSeparator />}
                              {canResetMfa && user.twoFactorEnabled && (
                                <DropdownMenuItem disabled={locked} onSelect={() => setResettingTwoFactor(user)}>
                                  <ShieldOff />
                                  {t('users.twoFactorReset.open')}
                                </DropdownMenuItem>
                              )}
                              {canResetMfa && user.passkeyCount > 0 && (
                                <DropdownMenuItem disabled={locked} onSelect={() => setResettingPasskeys(user)}>
                                  <Fingerprint />
                                  {t('users.passkeysReset.open')}
                                </DropdownMenuItem>
                              )}
                              {isAdministrator && !self && (
                                <DropdownMenuItem onSelect={() => setChangingSuspension(user)}>
                                  {user.isSuspended ? <ShieldCheck /> : <ShieldOff />}
                                  {t(user.isSuspended ? 'users.suspension.reactivate' : 'users.suspension.suspend')}
                                </DropdownMenuItem>
                              )}
                              {canDelete && <DropdownMenuSeparator />}
                              {canDelete && <DropdownMenuItem
                                variant="destructive"
                                disabled={locked || self}
                                title={self ? t('users.cannotDeleteSelf') : locked ? t('users.administratorOnly') : undefined}
                                onSelect={() => setDeleting(user)}
                              >
                                <Trash2 />
                                {t('common.delete')}
                              </DropdownMenuItem>}
                            </DropdownMenuContent>
                          </DropdownMenu>
                        </div>
                      </TableCell>
                    </TableRow>
                  )
                })}
              </TableBody>
            </Table>

            <nav aria-label={t('users.pagination')} className="mt-4 flex items-center justify-between gap-2 text-sm">
              <Button variant="outline" size="sm" disabled={!users.data.hasPrevious} onClick={() => setPage(page - 1)}>
                {t('common.previous')}
              </Button>
              <span className="text-muted-foreground text-center">
                {t('users.pageOf', {
                  page: users.data.page,
                  total: users.data.totalPages,
                  count: users.data.totalCount,
                })}
              </span>
              <Button variant="outline" size="sm" disabled={!users.data.hasNext} onClick={() => setPage(page + 1)}>
                {t('common.next')}
              </Button>
            </nav>
          </>
        )}
      </Section>

      <UserFormDialog
        open={formOpen}
        user={editing}
        policy={session.passwordPolicy}
        onClose={() => setFormOpen(false)}
        onSaved={() => void refresh()}
      />

      <UserAccessSheet user={accessUser} onClose={() => setAccessUser(null)} />

      <ImpersonateDialog user={impersonating} onClose={() => setImpersonating(null)} />
      <UserTokensDialog user={tokensOf} onClose={() => setTokensOf(null)} />
      <UserExternalLoginsDialog user={loginsOf} onClose={() => setLoginsOf(null)} />
      <UserSessionsDialog user={sessionsOf} onClose={() => setSessionsOf(null)} />
      <UserEmailDialog user={emailOf} onClose={() => setEmailOf(null)} onChanged={() => void refresh()} />
      <UserImportDialog
        open={importing}
        onClose={() => setImporting(false)}
        onImported={async () => {
          await refresh()
          await queryClient.invalidateQueries({ queryKey: invitationKeys.all })
        }}
      />

      <AlertDialog open={resettingTwoFactor !== null} onOpenChange={(open) => !open && setResettingTwoFactor(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {t('users.twoFactorReset.title', { name: resettingTwoFactor?.displayName ?? '' })}
            </AlertDialogTitle>
            <AlertDialogDescription>{t('users.twoFactorReset.description')}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{t('common.cancel')}</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={resetTwoFactor.isPending}
              onClick={(event) => {
                event.preventDefault()
                if (resettingTwoFactor) {
                  resetTwoFactor.mutate(resettingTwoFactor)
                }
              }}
            >
              {t('users.twoFactorReset.confirm')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={resettingPasskeys !== null} onOpenChange={(open) => !open && setResettingPasskeys(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t('users.passkeysReset.title', { name: resettingPasskeys?.displayName ?? '' })}</AlertDialogTitle>
            <AlertDialogDescription>
              {t('users.passkeysReset.description', { count: resettingPasskeys?.passkeyCount ?? 0 })}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{t('common.cancel')}</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={resetPasskeys.isPending}
              onClick={(event) => {
                event.preventDefault()
                if (resettingPasskeys) {
                  resetPasskeys.mutate(resettingPasskeys)
                }
              }}
            >
              {t('users.passkeysReset.confirm')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={changingSuspension !== null} onOpenChange={(open) => !open && setChangingSuspension(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {t(changingSuspension?.isSuspended ? 'users.suspension.reactivate' : 'users.suspension.suspend')}
              {' · '}{changingSuspension?.displayName}
            </AlertDialogTitle>
            <AlertDialogDescription>
              {t(changingSuspension?.isSuspended ? 'users.suspension.reactivateDescription' : 'users.suspension.suspendDescription')}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{t('common.cancel')}</AlertDialogCancel>
            <AlertDialogAction
              disabled={suspend.isPending}
              onClick={(event) => {
                event.preventDefault()
                if (changingSuspension) suspend.mutate(changingSuspension)
              }}
            >
              {t(changingSuspension?.isSuspended ? 'users.suspension.reactivate' : 'users.suspension.suspend')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={deleting !== null} onOpenChange={(open) => !open && setDeleting(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t('users.deleteTitle', { name: deleting?.displayName ?? '' })}</AlertDialogTitle>
            <AlertDialogDescription>{t('users.deleteDescription', { email: deleting?.email ?? '' })}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{t('common.cancel')}</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={(event) => {
                event.preventDefault()
                if (deleting) {
                  remove.mutate(deleting)
                }
              }}
            >
              {t('common.delete')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}

function UserFormDialog({
  open,
  user,
  policy,
  onClose,
  onSaved,
}: {
  open: boolean
  user: UserSummary | null
  policy: PasswordPolicy
  onClose: () => void
  onSaved: () => void
}) {
  // The content unmounts while closed, so the form starts from fresh state on every opening.
  return (
    <Dialog open={open} onOpenChange={(next) => !next && onClose()}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
        <UserForm user={user} policy={policy} onClose={onClose} onSaved={onSaved} />
      </DialogContent>
    </Dialog>
  )
}

type AccountField = 'email' | 'password'

const USER_FORM_TABS = ['account', 'profile', 'address'] as const

type UserFormTab = (typeof USER_FORM_TABS)[number]

/** The dialog tab a field is on. Server field names arrive camelCased, like the form's own. */
function tabOfField(field: string): UserFormTab {
  const group = USER_DETAILS_GROUP_OF[field as UserDetailsField]

  if (group === undefined) {
    return 'account'
  }

  return group === 'address' ? 'address' : 'profile'
}

function UserForm({
  user,
  policy,
  onClose,
  onSaved,
}: {
  user: UserSummary | null
  policy: PasswordPolicy
  onClose: () => void
  onSaved: () => void
}) {
  const { t } = useI18n()
  const editing = user !== null
  const { isAdministrator, user: me } = useSession()
  const self = user !== null && user.id === me?.id
  const [email, setEmail] = useState(user?.email ?? '')
  const [password, setPassword] = useState('')
  const [details, setDetails] = useState<UserDetailsForm>(user ? detailsToForm(user) : EMPTY_DETAILS)
  const [administrator, setAdministrator] = useState(user?.isAdministrator ?? false)
  const [errors, setErrors] = useState<Partial<Record<AccountField | UserDetailsField, string>>>({})
  const [tab, setTab] = useState<UserFormTab>('account')

  // Built from the policy the server published, so this form cannot quietly disagree with what the user
  // store will accept.
  const schema = useMemo(
    () =>
      z.object({
        email: z.string().trim().min(1, t('validation.emailRequiredNew')).email(t('validation.emailInvalid')),
        password: editing ? z.string() : newPasswordSchema(policy, t, t('validation.passwordRequiredNew')),
        ...userDetailsShape(t),
      }),
    [editing, policy, t],
  )

  const save = useMutation({
    mutationFn: () => {
      const body = { ...formToDetails(details), isAdministrator: administrator }

      return user
        ? userAdminApi.update(user.id, body)
        : userAdminApi.create({ ...body, email: email.trim(), password })
    },
    meta: { handlesErrors: true },
    onSuccess: (saved) => {
      notify.success(editing ? t('users.edit.saved') : t('users.create.created'), saved.email)
      onSaved()
      onClose()
    },
    onError: (failure) => {
      showFirstInvalidTab(Object.keys(serverFieldErrors(failure)))
      reportFormError(failure, editing ? t('users.edit.failed') : t('users.create.failed'))
    },
  })

  /** Errors can sit on a tab that is not showing; open the first tab that has one so it is seen. */
  function showFirstInvalidTab(fields: readonly string[]) {
    const invalid = new Set(fields.map((field) => tabOfField(field)))
    const first = USER_FORM_TABS.find((entry) => invalid.has(entry))

    if (first) {
      setTab(first)
    }
  }

  function submit(event: FormEvent) {
    event.preventDefault()

    const parsed = schema.safeParse({ email, password, ...details })

    if (!parsed.success) {
      const found = zodFieldErrors<AccountField | UserDetailsField>(parsed.error)
      setErrors(found)
      showFirstInvalidTab(Object.keys(found))

      return
    }

    setErrors({})
    save.mutate()
  }

  const serverErrors = serverFieldErrors(save.error)
  const errorFor = (field: AccountField | UserDetailsField) => errors[field] ?? serverErrors[field]?.[0]
  const detailErrors = Object.fromEntries(
    Object.keys(USER_DETAILS_GROUP_OF).map((field) => [field, errorFor(field as UserDetailsField)]),
  )

  return (
    <>
      <DialogHeader>
        <DialogTitle>{editing ? t('users.edit.title') : t('users.create.title')}</DialogTitle>
        <DialogDescription>{editing ? t('users.edit.description') : t('users.create.description')}</DialogDescription>
      </DialogHeader>

      <form id="user-form" onSubmit={submit} noValidate>
        <Tabs value={tab} onValueChange={(value) => setTab(value as UserFormTab)}>
          <TabsList variant="line" className="max-w-full flex-wrap justify-start group-data-[orientation=horizontal]/tabs:h-auto">
            <TabsTrigger value="account">{t('users.tab.account')}</TabsTrigger>
            <TabsTrigger value="profile">{t('users.tab.profile')}</TabsTrigger>
            <TabsTrigger value="address">{t('users.tab.address')}</TabsTrigger>
          </TabsList>
          <Separator className="-mt-2" />

          <TabsContent value="account" className="grid gap-6 pt-4">
            <fieldset className="grid gap-3">
              {/* The tab already says "Account"; the legend stays for screen readers. */}
              <legend className="sr-only">{t('profile.section.account')}</legend>
              <div className="grid items-start gap-5 sm:grid-cols-2">
                <FormField label={t('common.email')} htmlFor="user-email" error={errorFor('email')}>
                  <Input
                    type="email"
                    autoComplete="off"
                    disabled={editing}
                    value={email}
                    onChange={(event) => setEmail(event.target.value)}
                  />
                </FormField>

                {!editing && (
                  <FormField
                    label={t('common.password')}
                    htmlFor="user-password"
                    error={errorFor('password')}
                    hint={describePasswordPolicy(policy, t)}
                  >
                    <Input
                      type="password"
                      autoComplete="new-password"
                      value={password}
                      onChange={(event) => setPassword(event.target.value)}
                    />
                  </FormField>
                )}
              </div>

              {/* Only an administrator sees the flag; nobody can change their own. */}
              {isAdministrator && (
                <div className="flex items-start justify-between gap-4 rounded-md border p-3">
                  <div className="grid gap-1">
                    <Label htmlFor="user-administrator">{t('users.administrator')}</Label>
                    <p className="text-muted-foreground text-xs">
                      {self ? t('users.administratorSelfHint') : t('users.administratorHint')}
                    </p>
                  </div>
                  <Switch
                    id="user-administrator"
                    checked={administrator}
                    disabled={self}
                    onCheckedChange={setAdministrator}
                  />
                </div>
              )}
            </fieldset>

            <Separator />

            {user ? (
              <AvatarUpload
                user={user}
                upload={(image) => userAdminApi.uploadAvatar(user.id, image)}
                remove={() => userAdminApi.removeAvatar(user.id)}
                onChanged={onSaved}
              />
            ) : (
              <p className="text-muted-foreground text-sm">{t('users.avatarAfterCreate')}</p>
            )}
          </TabsContent>

          <TabsContent value="profile" className="grid gap-6 pt-4">
            <UserDetailsFields
              idPrefix="user"
              groups={['personal', 'work']}
              values={details}
              onChange={(field, value) => setDetails((current) => ({ ...current, [field]: value }))}
              errors={detailErrors}
            />
          </TabsContent>

          <TabsContent value="address" className="grid gap-6 pt-4">
            <UserDetailsFields
              idPrefix="user"
              groups={['address']}
              values={details}
              onChange={(field, value) => setDetails((current) => ({ ...current, [field]: value }))}
              errors={detailErrors}
            />
          </TabsContent>
        </Tabs>
      </form>

      <DialogFooter>
        <Button variant="outline" onClick={onClose}>
          {t('common.cancel')}
        </Button>
        <Button type="submit" form="user-form" disabled={save.isPending}>
          {save.isPending && <Loader2 className="animate-spin" />}
          {save.isPending ? t('common.saving') : editing ? t('common.save') : t('users.create.submit')}
        </Button>
      </DialogFooter>
    </>
  )
}
