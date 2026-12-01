import { useState } from 'react'
import { Link } from 'react-router-dom'
import { PageHeader } from '@/components/PageHeader'
import { Section } from '@/components/Section'
import { PeriodPicker, StatisticsLink, StatisticsOverview } from '@/components/StatisticsOverview'
import type { StatisticsPeriod } from '@/lib/statistics'
import { Button } from '@/components/ui/button'
import { useSession } from '@/hooks/useSession'
import { useI18n } from '@/i18n/useI18n'

/**
 * The activity overview and shortcuts to the user's portal pages.
 */
export function DashboardPage() {
  const { user, canOpen } = useSession()
  const { t } = useI18n()
  const [days, setDays] = useState<StatisticsPeriod>(7)

  return (
    <>
      <PageHeader
        title={t('dashboard.welcome', { name: user?.displayName ?? user?.email ?? '' })}
        description={t('dashboard.signedIn')}
      />

      {canOpen('statistics') && (
        <section aria-labelledby="overview-title" className="mb-8 grid grid-cols-1 gap-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 id="overview-title" className="text-muted-foreground text-sm font-medium">
              {t('dashboard.overview')}
            </h2>
            <div className="flex flex-wrap items-center gap-2">
              <PeriodPicker value={days} onChange={setDays} />
              <StatisticsLink />
            </div>
          </div>
          <StatisticsOverview days={days} compact />
        </section>
      )}

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <Section title={t('launchpad.title')}>
          <Button asChild variant="outline" size="sm">
            <Link to="/">{t('access.effective.catalog')}</Link>
          </Button>
        </Section>

        <Section title={t('dashboard.account.title')} description={t('dashboard.account.description')}>
          <Button asChild variant="outline" size="sm">
            <Link to="/account">{t('dashboard.account.open')}</Link>
          </Button>
        </Section>

        {canOpen('users') && (
          <Section title={t('dashboard.users.title')} description={t('dashboard.users.description')}>
            <div className="flex flex-wrap gap-2">
              <Button asChild variant="outline" size="sm">
                <Link to="/admin/users">{t('dashboard.users.manage')}</Link>
              </Button>
              {canOpen('users.invite') && (
                <Button asChild variant="outline" size="sm">
                  <Link to="/admin/invitations">{t('nav.invitations')}</Link>
                </Button>
              )}
            </div>
          </Section>
        )}

        <ShortcutSection
          title={t('dashboard.access.title')}
          description={t('dashboard.access.description')}
          links={[
            { to: '/admin/access', label: t('nav.access'), page: 'access' },
            { to: '/admin/access-requests', label: t('nav.accessRequests'), page: 'access-requests' },
            { to: '/admin/applications', label: t('nav.applications'), page: 'applications' },
            { to: '/admin/groups', label: t('nav.groups'), page: 'groups' },
            { to: '/admin/organizations', label: t('nav.organizations'), page: 'organizations' },
          ]}
        />
      </div>
    </>
  )
}

interface Shortcut {
  readonly to: string
  readonly label: string
  /** Portal page key; the link shows only to holders of the page and administrators. */
  readonly page: string
}

/** A card of links to administration pages, keeping only those the user may open (none: no card). */
function ShortcutSection({ title, description, links }: { title: string; description: string; links: Shortcut[] }) {
  const { canOpen } = useSession()
  const visible = links.filter((link) => canOpen(link.page))

  if (visible.length === 0) {
    return null
  }

  return (
    <Section title={title} description={description}>
      <div className="flex flex-wrap gap-2">
        {visible.map((link) => (
          <Button key={link.to} asChild variant="outline" size="sm">
            <Link to={link.to}>{link.label}</Link>
          </Button>
        ))}
      </div>
    </Section>
  )
}
