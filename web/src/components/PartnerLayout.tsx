import { Link, Outlet } from 'react-router-dom'
import { useAuth } from '../auth/useAuth'
import Logo from './Logo'

/** Frame around a sales partner's pages. A partner has no school, so no sidebar. */
export default function PartnerLayout() {
  const { logout } = useAuth()
  const linkClass =
    'min-h-11 px-2 inline-flex items-center text-sm text-gray-600 hover:text-gray-900'
  return (
    <div className="min-h-dvh bg-brand-50">
      <header className="bg-white border-b border-gray-200">
        <div className="max-w-xl mx-auto px-4 py-2 flex items-center gap-1">
          <Link to="/partner" className="flex-1 flex items-center gap-2.5">
            <Logo variant="light" size={24} />
            <span className="font-display text-lg font-semibold text-brand-800">
              Skoleoverblikket
            </span>
          </Link>
          <Link to="/min-konto" className={linkClass}>
            Min konto
          </Link>
          <button type="button" onClick={logout} className={linkClass}>
            Log ud
          </button>
        </div>
      </header>
      <main className="max-w-xl mx-auto px-4 py-6 space-y-6">
        <Outlet />
      </main>
    </div>
  )
}
