import { useQuery } from '@tanstack/react-query'
import { ArrowUpRight, History } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { accessKeys, launchpadApi } from '@/api/access'
import type { ApplicationCatalogItem } from '@/api/types'
import { PageHeader } from '@/components/PageHeader'
import { RequestAccessControl } from '@/components/RequestAccess'
import { EmptyState, ErrorPanel, LoadingState } from '@/components/StatePanels'
import { FilterSelect, TableToolbar } from '@/components/TableToolbar'
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { formatDate } from '@/i18n/store'
import { useI18n } from '@/i18n/useI18n'
import { describeError, traceIdOf } from '@/lib/errors'
import { matchesSearch } from '@/lib/tableFilter'

const FILTERS = ['available', 'requestable', 'pending', 'temporary'] as const

function matchesStatus(app: ApplicationCatalogItem, filter: string) {
  switch (filter) {
    case 'available':
      return app.baseUrl !== null
    case 'requestable':
      return app.canRequest && app.latestRequest?.status !== 'pending'
    case 'pending':
      return app.latestRequest?.status === 'pending'
    case 'temporary':
      return app.expiresAtUtc !== null || app.renewableUntilUtc !== null
    default:
      return true
  }
}

export function HomePage() {
  const { t } = useI18n()
  const [search, setSearch] = useState('')
  const [filter, setFilter] = useState('')
  const apps = useQuery({
    queryKey: accessKeys.launchpad,
    queryFn: ({ signal }) => launchpadApi.catalog(signal),
  })

  const visible = apps.data?.filter((app) =>
    matchesSearch(search, app.displayName, app.description, app.clientId) && matchesStatus(app, filter),
  ) ?? []

  return (
    <>
      <PageHeader
        title={t('launchpad.title')}
        actions={
          <Button asChild size="sm" variant="outline">
            <Link to="/account?tab=requests">
              <History />
              {t('account.requests.title')}
            </Link>
          </Button>
        }
      />
      {apps.isPending ? (
        <LoadingState />
      ) : apps.isError ? (
        <ErrorPanel message={describeError(apps.error)} traceId={traceIdOf(apps.error)} onRetry={() => void apps.refetch()} />
      ) : apps.data.length === 0 ? (
        <EmptyState title={t('launchpad.empty')} description={t('launchpad.emptyHint')} />
      ) : (
        <>
          <TableToolbar
            search={search}
            onSearchChange={setSearch}
            searchPlaceholder={t('launchpad.search')}
            filtersActive={search !== '' || filter !== ''}
            onReset={() => {
              setSearch('')
              setFilter('')
            }}
            resultCount={visible.length}
          >
            <FilterSelect
              label={t('common.status')}
              value={filter}
              onChange={setFilter}
              options={FILTERS.map((value) => ({ value, label: t(`launchpad.filter.${value}`) }))}
            />
          </TableToolbar>

          {visible.length === 0 ? (
            <p className="text-muted-foreground rounded-lg border border-dashed p-8 text-center text-sm">{t('table.noResults')}</p>
          ) : (
            <ul className="grid gap-3 sm:grid-cols-2 sm:gap-4 xl:grid-cols-3">
              {visible.map((app) => (
                <li key={app.id} className="min-w-0">
                  <ApplicationCard app={app} />
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </>
  )
}

function ApplicationCard({ app }: { app: ApplicationCatalogItem }) {
  const { t } = useI18n()
  const { outcome } = app
  const action = app.renewableUntilUtc ? 'renew' : app.canRequest ? 'request' : null
  const end = app.renewableUntilUtc ?? app.expiresAtUtc
  const date = end ? formatDate(end, { dateStyle: 'medium', timeStyle: 'short' }) : null
  const request = app.latestRequest
  const showRequest = action || request?.status === 'pending' || request?.status === 'rejected'

  return (
    <Card className="h-full gap-4 py-4">
      <CardHeader className="flex items-start gap-3">
        <Avatar aria-hidden="true" className="size-11 shrink-0 rounded-lg">
          {app.iconUrl && <AvatarImage src={app.iconUrl} alt="" className="object-contain" />}
          <AvatarFallback className="bg-primary text-primary-foreground rounded-lg text-base font-semibold">
            {Array.from(app.displayName)[0]}
          </AvatarFallback>
        </Avatar>
        <div className="min-w-0 space-y-1 wrap-anywhere">
          <CardTitle className="text-base leading-snug">
            <h2>{app.displayName}</h2>
          </CardTitle>
          {app.description && <CardDescription>{app.description}</CardDescription>}
        </div>
      </CardHeader>

      <CardContent className="mt-auto grid justify-items-start gap-2.5">
        {outcome && outcome !== 'granted' && (
          <Badge variant={outcome === 'organization_choice' ? 'outline' : 'secondary'}>
            {outcome === 'mfa_required' ? t('access.effective.organizationMfa')
              : outcome === 'impersonation' ? t('accessDenied.blockedTitle')
              : t(`access.effective.${outcome}`)}
          </Badge>
        )}
        {date && outcome !== 'inactive' && (
          <Badge variant="outline">
            {t(app.renewableUntilUtc ? 'launchpad.personalExpiry' : 'access.expiry.badge', { date })}
          </Badge>
        )}
        {outcome === 'organization_required' && (
          <>
            <p className="text-muted-foreground text-sm">{t('accessDenied.organization')}</p>
            <Button asChild size="sm" variant="outline">
              <Link to="/account?tab=organizations">{t('nav.organizations')}</Link>
            </Button>
          </>
        )}
        {outcome === 'mfa_required' && (
          <>
            <p className="text-muted-foreground text-sm">{t('accessDenied.mfa')}</p>
            <Button asChild size="sm" variant="outline">
              <Link to="/account?tab=security">{t('launchpad.security')}</Link>
            </Button>
          </>
        )}
        {outcome === 'impersonation' && <p className="text-muted-foreground text-sm">{t('accessDenied.impersonation')}</p>}

        <div className="flex w-full flex-wrap items-start gap-2">
          {app.baseUrl && (
            <Button asChild size="sm">
              <a
                href={app.baseUrl}
                target="_blank"
                rel="noopener noreferrer"
                aria-label={t('launchpad.openContext', { application: app.displayName }) + ' · ' + t('launchpad.newTab')}
              >
                {t('launchpad.open')}
                <ArrowUpRight />
              </a>
            </Button>
          )}
          {showRequest && <RequestAccessControl application={app} action={action} />}
        </div>
      </CardContent>
    </Card>
  )
}
