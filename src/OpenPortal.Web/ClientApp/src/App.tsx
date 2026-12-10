import { MutationCache, QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { Fragment, lazy, Suspense, type PropsWithChildren } from 'react'
import { RouterProvider, createBrowserRouter, useLocation } from 'react-router-dom'
import { ApiError } from '@/api/client'
import type { Crumb, RouteHandle } from '@/components/AppBreadcrumbs'
import { ErrorBoundary } from '@/components/ErrorBoundary'
import { LoadingState } from '@/components/StatePanels'
import { ThemeProvider } from '@/components/theme-provider'
import { I18nProvider, LanguageSync } from '@/i18n/I18nProvider'
import { translate } from '@/i18n/store'
import { Toaster } from '@/components/ui/sonner'
import { TooltipProvider } from '@/components/ui/tooltip'
import { notify } from '@/hooks/useToast'
import { SESSION_QUERY_KEY } from '@/hooks/useSession'
import { NotFoundPage } from '@/pages/NotFoundPage'
import { SignInPage } from '@/pages/SignInPage'
import { AuthLayout } from '@/routes/AuthLayout'
import { AccountGate, PageRoute, ProtectedRoute, PublicOnlyRoute } from '@/routes/guards'

// Route guards render before page chunks are requested.
const AcceptInvitationPage = lazy(() => import('@/pages/AcceptInvitationPage').then((module) => ({ default: module.AcceptInvitationPage })))
const AccessDeniedPage = lazy(() => import('@/pages/AccessDeniedPage').then((module) => ({ default: module.AccessDeniedPage })))
const AccountPage = lazy(() => import('@/pages/AccountPage').then((module) => ({ default: module.AccountPage })))
const AdminAccessPage = lazy(() => import('@/pages/AdminAccessPage').then((module) => ({ default: module.AdminAccessPage })))
const AdminLegalPage = lazy(() => import('@/pages/AdminLegalPage').then((module) => ({ default: module.AdminLegalPage })))
const AcceptLegalPage = lazy(() => import('@/pages/LegalPages').then((module) => ({ default: module.AcceptLegalPage })))
const LegalDocumentPage = lazy(() => import('@/pages/LegalPages').then((module) => ({ default: module.LegalDocumentPage })))
const SecuritySetupPage = lazy(() => import('@/pages/SecuritySetupPage').then((module) => ({ default: module.SecuritySetupPage })))
const SignOutPage = lazy(() => import('@/pages/SignOutPage').then((module) => ({ default: module.SignOutPage })))
const DeletionPendingPage = lazy(() => import('@/pages/DeletionPendingPage').then((module) => ({ default: module.DeletionPendingPage })))
const AdminAnnouncementsPage = lazy(() => import('@/pages/AdminAnnouncementsPage').then((module) => ({ default: module.AdminAnnouncementsPage })))
const AdminAccessRequestsPage = lazy(() => import('@/pages/AdminAccessRequestsPage').then((module) => ({ default: module.AdminAccessRequestsPage })))
const AdminAccessReviewsPage = lazy(() => import('@/pages/AdminAccessReviewsPage').then((module) => ({ default: module.AdminAccessReviewsPage })))
const AdminInvitationsPage = lazy(() => import('@/pages/AdminInvitationsPage').then((module) => ({ default: module.AdminInvitationsPage })))
const AdminOrganizationsPage = lazy(() => import('@/pages/AdminOrganizationsPage').then((module) => ({ default: module.AdminOrganizationsPage })))
const AdminStatisticsPage = lazy(() => import('@/pages/AdminStatisticsPage').then((module) => ({ default: module.AdminStatisticsPage })))
const ConfirmEmailPage = lazy(() => import('@/pages/ConfirmEmailPage').then((module) => ({ default: module.ConfirmEmailPage })))
const ConfirmEmailChangePage = lazy(() => import('@/pages/ConfirmEmailChangePage').then((module) => ({ default: module.ConfirmEmailChangePage })))
const ForgotPasswordPage = lazy(() => import('@/pages/PasswordRecoveryPages').then((module) => ({ default: module.ForgotPasswordPage })))
const ResetPasswordPage = lazy(() => import('@/pages/PasswordRecoveryPages').then((module) => ({ default: module.ResetPasswordPage })))
const NotificationsPage = lazy(() => import('@/pages/NotificationsPage').then((module) => ({ default: module.NotificationsPage })))
const RegisterPage = lazy(() => import('@/pages/RegisterPage').then((module) => ({ default: module.RegisterPage })))
const SelectOrganizationPage = lazy(() => import('@/pages/SelectOrganizationPage').then((module) => ({ default: module.SelectOrganizationPage })))
const AdminApplicationsPage = lazy(() => import('@/pages/AdminApplicationsPage').then((module) => ({ default: module.AdminApplicationsPage })))
const AdminAuditPage = lazy(() => import('@/pages/AdminAuditPage').then((module) => ({ default: module.AdminAuditPage })))
const AdminSettingsPage = lazy(() => import('@/pages/AdminSettingsPage').then((module) => ({ default: module.AdminSettingsPage })))
const AdminSystemPage = lazy(() => import('@/pages/AdminSystemPage').then((module) => ({ default: module.AdminSystemPage })))
const AdminGroupsPage = lazy(() => import('@/pages/AdminGroupsPage').then((module) => ({ default: module.AdminGroupsPage })))
const AdminPagePermissionsPage = lazy(() => import('@/pages/AdminPagePermissionsPage').then((module) => ({ default: module.AdminPagePermissionsPage })))
const AdminUsersPage = lazy(() => import('@/pages/AdminUsersPage').then((module) => ({ default: module.AdminUsersPage })))
const ConsentPage = lazy(() => import('@/pages/ConsentPages').then((module) => ({ default: module.ConsentPage })))
const DevicePage = lazy(() => import('@/pages/ConsentPages').then((module) => ({ default: module.DevicePage })))
const DashboardPage = lazy(() => import('@/pages/DashboardPage').then((module) => ({ default: module.DashboardPage })))
const HomePage = lazy(() => import('@/pages/HomePage').then((module) => ({ default: module.HomePage })))
const AppLayout = lazy(() => import('@/routes/AppLayout').then((module) => ({ default: module.AppLayout })))

/**
 * Mutations a form handles itself set `meta: { handlesErrors: true }`. Every other failed mutation gets a
 * toast here, so a failure can never be silent just because one call site forgot an `onError`.
 * A 401 means the session ended; refreshing it lets the route guards send the user to /sign-in.
 */
const mutationCache = new MutationCache({
  onError: (error, _variables, _context, mutation) => {
    if (mutation.meta?.handlesErrors) {
      return
    }

    if (error instanceof ApiError && error.isUnauthenticated) {
      notify.warning(translate('clientError.sessionEnded'), translate('clientError.signInAgain'))
      void queryClient.invalidateQueries({ queryKey: SESSION_QUERY_KEY })

      return
    }

    notify.fromError(error, translate('clientError.actionFailed'))
  },
})

/**
 * Shared client defaults.
 *
 * The single retry that matters is for GET requests: a failed read can be retried safely, while retrying a
 * write risks duplicating a side effect the server already committed. Anything the server rejected is not
 * retried at all, because repeating a request it has already judged invalid only delays the same answer.
 */
const queryClient = new QueryClient({
  mutationCache,
  defaultOptions: {
    queries: {
      staleTime: 30_000,
      retry: (failureCount, error) => {
        if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
          return false
        }

        return failureCount < 2
      },
      refetchOnWindowFocus: false,
    },
    mutations: {
      retry: false,
    },
  },
})

const crumbs = (...steps: Crumb[]): RouteHandle => ({ crumbs: steps })
const page = (key: string, ...steps: Crumb[]): RouteHandle => ({ crumbs: steps, page: key })

/** A new link to the same list starts with that link's filters instead of the previous visit's state. */
function AdminList({ children }: PropsWithChildren) {
  const { key } = useLocation()
  return <Fragment key={key}>{children}</Fragment>
}

const router = createBrowserRouter([
  {
    errorElement: <ErrorBoundary />,
    children: [
      {
        element: <PublicOnlyRoute />,
        children: [
          {
            element: <AuthLayout />,
            children: [
              { path: 'sign-in', element: <SignInPage /> },
              { path: 'register', element: <RegisterPage /> },
              { path: 'invitation', element: <AcceptInvitationPage /> },
              { path: 'forgot-password', element: <ForgotPasswordPage /> },
            ],
          },
        ],
      },
      {
        // An emailed link may be opened signed in or not, on any device: no guard either way.
        element: <AuthLayout />,
        children: [
          { path: 'confirm-email', element: <ConfirmEmailPage /> },
          { path: 'confirm-email-change', element: <ConfirmEmailChangePage /> },
          { path: 'reset-password', element: <ResetPasswordPage /> },
          { path: 'sign-out', element: <SignOutPage /> },
        ],
      },
      {
        // The privacy notice and the terms of use are for everyone: the registration form links them.
        element: <AuthLayout wide />,
        children: [
          { path: 'privacy', element: <LegalDocumentPage kind="privacy" /> },
          { path: 'terms', element: <LegalDocumentPage kind="terms" /> },
        ],
      },
      {
        element: <ProtectedRoute />,
        children: [
          {
            // What the account must settle before the portal: shown outside its frame.
            element: <AuthLayout wide />,
            children: [
              { path: 'legal/accept', element: <AcceptLegalPage /> },
              { path: 'account/security-setup', element: <SecuritySetupPage /> },
              { path: 'account/deletion', element: <DeletionPendingPage /> },
              { path: 'consent', element: <ConsentPage /> },
              { path: 'device', element: <DevicePage /> },
            ],
          },
          {
            element: <AccountGate />,
            children: [
              {
                element: <AppLayout />,
                // Each `handle.crumbs` adds steps to the header breadcrumb trail (see AppBreadcrumbs).
                children: [
                  { index: true, element: <HomePage />, handle: crumbs({ labelKey: 'nav.home', to: '/' }) },
                  { path: 'dashboard', element: <DashboardPage />, handle: crumbs({ labelKey: 'nav.dashboard' }) },
                  { path: 'account', element: <AccountPage />, handle: crumbs({ labelKey: 'nav.account' }) },
                  { path: 'access-denied', element: <AccessDeniedPage />, handle: crumbs({ labelKey: 'nav.accessDenied' }) },
                  { path: 'notifications', element: <NotificationsPage />, handle: crumbs({ labelKey: 'nav.notifications' }) },
                  {
                    path: 'select-organization',
                    element: <SelectOrganizationPage />,
                    handle: crumbs({ labelKey: 'nav.selectOrganization' }),
                  },
                  {
                    // Each route names its portal page (`page`, a server `PortalPages` key); PageRoute lets in the
                    // groups granted that page and administrators. A route without a page is for administrators only.
                    element: <PageRoute />,
                    handle: crumbs({ labelKey: 'nav.administration' }),
                    children: [
                      {
                        handle: crumbs({ labelKey: 'nav.identity' }),
                        children: [
                          { path: 'admin/users', element: <AdminList><AdminUsersPage /></AdminList>, handle: page('users', { labelKey: 'nav.users' }) },
                          {
                            path: 'admin/invitations',
                            element: <AdminInvitationsPage />,
                            handle: page('users.invite', { labelKey: 'nav.invitations' }),
                          },
                          { path: 'admin/groups', element: <AdminList><AdminGroupsPage /></AdminList>, handle: page('groups', { labelKey: 'nav.groups' }) },
                          {
                            path: 'admin/organizations',
                            element: <AdminList><AdminOrganizationsPage /></AdminList>,
                            handle: page('organizations', { labelKey: 'nav.organizations' }),
                          },
                          { path: 'admin/access', element: <AdminAccessPage />, handle: page('access', { labelKey: 'nav.access' }) },
                          {
                            path: 'admin/access-requests',
                            element: <AdminAccessRequestsPage />,
                            handle: page('access-requests', { labelKey: 'nav.accessRequests' }),
                          },
                          {
                            path: 'admin/access-reviews',
                            element: <AdminAccessReviewsPage />,
                            handle: page('access-reviews', { labelKey: 'nav.accessReviews' }),
                          },
                          {
                            path: 'admin/access-reviews/:reviewId',
                            element: <AdminAccessReviewsPage />,
                            handle: page('access-reviews', { labelKey: 'nav.accessReviews' }),
                          },
                          {
                            path: 'admin/page-permissions',
                            element: <AdminPagePermissionsPage />,
                            handle: crumbs({ labelKey: 'nav.pagePermissions' }),
                          },
                        ],
                      },
                      {
                        path: 'admin/applications',
                        element: <AdminApplicationsPage />,
                        handle: page('applications', { labelKey: 'nav.applications' }),
                      },
                      {
                        handle: crumbs({ labelKey: 'nav.security' }),
                        children: [
                          {
                            path: 'admin/statistics',
                            element: <AdminStatisticsPage />,
                            handle: page('statistics', { labelKey: 'nav.statistics' }),
                          },
                          { path: 'admin/audit', element: <AdminAuditPage />, handle: page('audit', { labelKey: 'nav.audit' }) },
                          {
                            path: 'admin/legal',
                            element: <AdminLegalPage />,
                            handle: page('legal', { labelKey: 'nav.legal' }),
                          },
                          // No page: portal settings are for administrators only.
                          { path: 'admin/settings', element: <AdminSettingsPage />, handle: crumbs({ labelKey: 'nav.settings' }) },
                          { path: 'admin/system', element: <AdminSystemPage />, handle: crumbs({ labelKey: 'nav.system' }) },
                        ],
                      },
                      {
                        handle: crumbs({ labelKey: 'nav.communication' }),
                        children: [
                          {
                            path: 'admin/announcements',
                            element: <AdminAnnouncementsPage />,
                            handle: page('announcements', { labelKey: 'nav.announcements' }),
                          },
                        ],
                      },
                    ],
                  },
                  { path: '*', element: <NotFoundPage />, handle: crumbs({ labelKey: 'nav.notFound' }) },
                ],
              },
            ],
          },
        ],
      },
    ],
  },
])

export function App() {
  return (
    <ThemeProvider>
      <I18nProvider>
        <QueryClientProvider client={queryClient}>
          <LanguageSync />
          <TooltipProvider>
            <Suspense fallback={<div className="p-6"><LoadingState /></div>}>
              <RouterProvider router={router} />
            </Suspense>
          </TooltipProvider>
          <Toaster />
        </QueryClientProvider>
      </I18nProvider>
    </ThemeProvider>
  )
}
