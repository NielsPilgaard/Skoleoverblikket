import { useEffect } from 'react'
import { Link, Navigate, Outlet, useLocation } from 'react-router-dom'
import Sidebar from './Sidebar'
import { useSchoolBrand } from './nav/useSchoolBrand'
import BottomBar from './nav/BottomBar'
import Logo from './Logo'
import ErrorBoundary from './ErrorBoundary'
import DataProcessingAgreementBanner from './DataProcessingAgreementBanner'
import NotificationBell from './NotificationBell'
import PartnerLayout from './PartnerLayout'
import { useQuery } from '@tanstack/react-query'
import { getApiV1BillingSubscriptionOptions } from '../api/generated/@tanstack/react-query.gen'
import { useAuth } from '../auth/useAuth'
import { startFeedback } from '../lib/feedback'

function SubscriptionBanner() {
  const { isAdmin } = useAuth()
  const { data } = useQuery({ ...getApiV1BillingSubscriptionOptions(), enabled: isAdmin })

  if (!isAdmin || !data || data.hasAccess) return null

  return (
    <div className="bg-red-50 border-b border-red-200 text-red-800 px-4 py-2.5 flex items-center justify-between gap-4 shrink-0">
      <p className="text-sm font-medium">Abonnement udløbet — abonner for at foretage ændringer.</p>
      <Link
        to="/abonnement"
        className="shrink-0 px-3 py-1 text-xs font-semibold bg-red-700 text-white rounded-lg hover:bg-red-800 transition-colors"
      >
        Forny abonnement
      </Link>
    </div>
  )
}

const moduleNames = { parent: 'Forældremodulet', board: 'Bestyrelsesmodulet' } as const

/**
 * Board and parent users only exist while their module is active, and the API rejects them
 * without it (ModuleAccessFilter). Returns the module to name when the person acts as such a
 * role and it's off. That only happens when every role they hold is off: AuthProvider otherwise
 * picks a role whose module is on.
 */
function useInactiveModule(): string | null {
  const { actingAs, schoolRoles, isSuperAdmin } = useAuth()
  if (isSuperAdmin || actingAs === null || actingAs === 'staff') return null
  return schoolRoles.some((r) => r.role === actingAs && !r.active) ? moduleNames[actingAs] : null
}

function ModuleInactiveScreen({ moduleName }: { moduleName: string }) {
  const { logout } = useAuth()
  return (
    <div className="min-h-screen flex items-center justify-center bg-gray-50 px-4">
      <div
        data-testid="module-inactive-screen"
        className="max-w-md w-full bg-white rounded-2xl shadow-xs border border-gray-200 p-8 space-y-4 text-center"
      >
        <div className="flex justify-center">
          <Logo variant="light" size={40} />
        </div>
        <p className="font-semibold text-gray-900">Modulet er ikke aktivt</p>
        <p className="text-sm text-gray-500">
          Skolen har ikke længere {moduleName}. Kontakt skolens kontor.
        </p>
        <button
          type="button"
          onClick={logout}
          className="px-4 py-2 text-sm bg-brand-600 text-white rounded-lg hover:bg-brand-700 transition-colors"
        >
          Log ud
        </button>
      </div>
    </div>
  )
}

/** Phones and tablets: logo, school name and the bell. Navigation is the bottom bar. */
function MobileTopBar() {
  const brand = useSchoolBrand()
  return (
    <header className="lg:hidden flex items-center gap-3 px-4 py-2 bg-white border-b border-gray-200 shrink-0">
      <Link to={brand.home} className="flex items-center gap-2.5 flex-1 min-w-0 min-h-11">
        {brand.logoUrl ? (
          <img src={brand.logoUrl} alt="" className="h-7 w-7 rounded-sm object-contain shrink-0" />
        ) : (
          <Logo variant="light" size={24} />
        )}
        <span className="font-display text-lg font-semibold text-brand-800 truncate">
          {brand.name ?? 'Skoleoverblikket'}
        </span>
      </Link>
      <NotificationBell />
    </header>
  )
}

export default function Layout() {
  const inactiveModule = useInactiveModule()
  const { isPartner } = useAuth()
  const { pathname } = useLocation()
  useEffect(startFeedback, [])

  // A partner has no school, so only the page about their own login has anything to show.
  if (isPartner) {
    return pathname === '/min-konto' ? <PartnerLayout /> : <Navigate to="/partner" replace />
  }

  if (inactiveModule) return <ModuleInactiveScreen moduleName={inactiveModule} />

  return (
    // data-sensitive: see lib/feedback.ts.
    <div data-sensitive className="flex h-dvh bg-brand-50 overflow-hidden">
      <Sidebar />

      {/* Ends above the phone's bottom bar, so page content and sticky footers never sit under it. */}
      <div className="flex-1 flex flex-col min-w-0 overflow-hidden pb-bottombar">
        <SubscriptionBanner />
        <DataProcessingAgreementBanner />
        <MobileTopBar />

        {/* Page content */}
        <main data-testid="app-main" className="flex-1 overflow-y-auto">
          <ErrorBoundary>
            <Outlet />
          </ErrorBoundary>
        </main>
      </div>

      <BottomBar />
    </div>
  )
}
