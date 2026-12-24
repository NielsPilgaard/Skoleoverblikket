import { useEffect, useMemo, useState } from 'react'
import { NavLink, useLocation } from 'react-router-dom'
import { useAuth } from '../auth/useAuth'
import { feedbackEnabled, openFeedback } from '../lib/feedback'
import Logo from './Logo'
import NotificationBell from './NotificationBell'
import RoleSwitcher from './RoleSwitcher'
import SidebarSearch from './nav/SidebarSearch'
import { useSchoolBrand } from './nav/useSchoolBrand'
import {
  buildNavBlocks,
  currentItem,
  type NavItem,
  navIcons,
  navTestId,
  useNavItems,
} from './nav/navItems'

export type { SidebarRoute } from './nav/navItems'

function navLinkClass({ isActive }: { isActive: boolean }) {
  return `flex items-center gap-3 px-3 py-2.5 rounded-md text-sm font-medium transition-colors ${
    isActive ? 'bg-brand-600 text-white' : 'text-brand-200 hover:bg-brand-800 hover:text-white'
  }`
}

function NavItemLink({ item }: { item: NavItem }) {
  return (
    <NavLink to={item.to} end={item.end} data-testid={navTestId(item.to)} className={navLinkClass}>
      <span className="shrink-0">{item.icon}</span>
      {item.label}
    </NavLink>
  )
}

const NAV_EXPANDED_GROUPS_KEY = 'nav-expanded-groups'
const DEFAULT_EXPANDED_GROUPS = ['Planlægning', 'Stamdata']

/** SVG contents for each group header's icon (24×24, stroked). */
const groupIcons: Record<string, React.ReactNode> = {
  Planlægning: (
    <>
      <rect x="3" y="3" width="18" height="18" rx="2" />
      <line x1="3" y1="9" x2="21" y2="9" />
      <line x1="9" y1="21" x2="9" y2="9" />
    </>
  ),
  Stamdata: (
    <>
      <ellipse cx="12" cy="5" rx="9" ry="3" />
      <path d="M21 12c0 1.66-4 3-9 3s-9-1.34-9-3" />
      <path d="M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5" />
    </>
  ),
  Kontakt: (
    <path d="M21 11.5a8.38 8.38 0 0 1-.9 3.8 8.5 8.5 0 0 1-7.6 4.7 8.38 8.38 0 0 1-3.8-.9L3 21l1.9-5.7a8.38 8.38 0 0 1-.9-3.8 8.5 8.5 0 0 1 4.7-7.6 8.38 8.38 0 0 1 3.8-.9h.5a8.48 8.48 0 0 1 8 8v.5z" />
  ),
  'Filer & Eksport': (
    <path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z" />
  ),
  Bestyrelse: (
    <>
      <rect x="2" y="7" width="20" height="14" rx="2" />
      <path d="M16 21V5a2 2 0 0 0-2-2h-4a2 2 0 0 0-2 2v16" />
    </>
  ),
}

/** Desktop navigation (lg and up). Phones use the bottom bar (nav/BottomBar.tsx). */
export default function Sidebar() {
  const { logout, userName } = useAuth()
  const { items, footer } = useNavItems()
  const brand = useSchoolBrand()
  const { pathname } = useLocation()

  const navBlocks = useMemo(() => buildNavBlocks(items), [items])
  const pages = useMemo(() => [...items, ...footer], [items, footer])

  const [expandedGroups, setExpandedGroups] = useState<Set<string>>(() => {
    try {
      const stored = localStorage.getItem(NAV_EXPANDED_GROUPS_KEY)
      if (stored) return new Set(JSON.parse(stored))
    } catch {
      // ignore malformed storage, fall through to default
    }
    return new Set(DEFAULT_EXPANDED_GROUPS)
  })

  const activeGroup = currentItem(pathname, items)?.group

  // Entering a page opens its group; "Skjul" can still close it while there.
  const [openedFor, setOpenedFor] = useState<string | undefined>()
  if (activeGroup !== openedFor) {
    setOpenedFor(activeGroup)
    if (activeGroup && !expandedGroups.has(activeGroup)) {
      setExpandedGroups(new Set(expandedGroups).add(activeGroup))
    }
  }

  useEffect(() => {
    localStorage.setItem(NAV_EXPANDED_GROUPS_KEY, JSON.stringify([...expandedGroups]))
  }, [expandedGroups])

  const toggleGroup = (group: string) => {
    setExpandedGroups((prev) => {
      const next = new Set(prev)
      if (next.has(group)) {
        next.delete(group)
      } else {
        next.add(group)
      }
      return next
    })
  }

  return (
    <aside className="hidden lg:flex h-full w-60 shrink-0 flex-col bg-brand-900 text-white">
      {/* Brand */}
      <div className="flex items-center justify-between px-5 py-5 border-b border-brand-700">
        <NavLink
          to={brand.home}
          className="flex items-center gap-2.5 min-w-0 hover:opacity-80 transition-opacity"
        >
          {brand.logoUrl ? (
            <img
              src={brand.logoUrl}
              alt=""
              className="h-7 w-7 rounded-sm object-contain shrink-0 bg-white/10"
            />
          ) : (
            <Logo variant="dark" size={28} />
          )}
          <div className="min-w-0">
            <span className="block font-display text-sm font-semibold tracking-tight text-white truncate">
              {brand.name ?? 'Skoleoverblikket'}
            </span>
            {brand.name ? (
              <span className="block text-xs text-brand-400">Skoleoverblikket</span>
            ) : null}
          </div>
        </NavLink>
        <div className="shrink-0">
          <NotificationBell variant="dark" />
        </div>
      </div>

      <SidebarSearch pages={pages} />

      {/* Nav */}
      <nav className="flex-1 px-3 py-4 overflow-y-auto [scrollbar-width:thin] [scrollbar-color:var(--color-brand-700)_transparent]">
        {navBlocks.map((block) => {
          if (block.kind === 'item') {
            return (
              <div key={block.item.to}>
                <NavItemLink item={block.item} />
              </div>
            )
          }

          const isCollapsed = !expandedGroups.has(block.group)

          return (
            <div key={block.group}>
              <button
                type="button"
                onClick={() => toggleGroup(block.group)}
                aria-expanded={!isCollapsed}
                data-testid={`nav-group-${block.group}`}
                className="group flex items-center gap-3 w-full mt-1 px-3 py-2.5 rounded-md text-sm font-bold text-white select-none hover:bg-brand-800"
              >
                <svg
                  width="18"
                  height="18"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  strokeWidth="2"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                  aria-hidden="true"
                >
                  {groupIcons[block.group]}
                </svg>
                {block.group}
                <span className="ml-auto flex items-center gap-1 rounded-full bg-white/10 px-2 py-0.5 text-xs font-semibold text-brand-200 group-hover:bg-white/20 group-hover:text-white">
                  {isCollapsed ? 'Vis' : 'Skjul'}
                  <svg
                    width="12"
                    height="12"
                    viewBox="0 0 24 24"
                    fill="none"
                    stroke="currentColor"
                    strokeWidth="2"
                    strokeLinecap="round"
                    strokeLinejoin="round"
                    aria-hidden="true"
                    className={`transition-transform duration-200 ${isCollapsed ? '' : 'rotate-180'}`}
                  >
                    <polyline points="6 9 12 15 18 9" />
                  </svg>
                </span>
              </button>
              <div
                className={`grid transition-[grid-template-rows] duration-200 ease-in-out ${
                  isCollapsed ? 'grid-rows-[0fr] pointer-events-none' : 'grid-rows-[1fr]'
                }`}
              >
                <div className="overflow-hidden ml-5 pl-1.5 border-l border-white/15">
                  {block.items.map((item) => (
                    <NavItemLink key={item.to} item={item} />
                  ))}
                </div>
              </div>
            </div>
          )
        })}
      </nav>

      {/* Footer */}
      <div className="px-3 py-4 border-t border-brand-700 space-y-2">
        {footer
          .filter((item) => item.to !== '/min-konto')
          .map((item) => (
            <NavItemLink key={item.to} item={item} />
          ))}
        {feedbackEnabled && (
          <button
            type="button"
            onClick={openFeedback}
            data-testid="feedback-button"
            className="flex items-center gap-3 w-full px-3 py-2.5 rounded-md text-sm font-medium text-brand-200 hover:bg-brand-800 hover:text-white transition-colors"
          >
            {navIcons.help}
            Meld fejl eller idé
          </button>
        )}
        <RoleSwitcher />
        <NavLink
          to="/min-konto"
          data-testid="nav-link-min-konto"
          title="Min konto"
          className={({ isActive }) =>
            `flex items-center gap-2 px-3 py-2 rounded-md transition-colors ${
              isActive ? 'bg-brand-600' : 'hover:bg-brand-800'
            }`
          }
        >
          <div className="flex items-center justify-center h-6 w-6 rounded-full bg-brand-600 shrink-0">
            {userName ? (
              <span className="text-xs font-semibold text-white leading-none">
                {[...userName][0].toUpperCase()}
              </span>
            ) : (
              <span className="text-white [&_svg]:size-3.5">{navIcons.person}</span>
            )}
          </div>
          <span className="min-w-0">
            {userName && <span className="block text-xs text-brand-300 truncate">{userName}</span>}
            <span className="block text-xs font-semibold text-white">Min konto</span>
          </span>
        </NavLink>
        <button
          type="button"
          onClick={logout}
          data-testid="logout-button"
          className="flex items-center gap-3 w-full px-3 py-2.5 rounded-md text-sm font-medium text-brand-200 hover:bg-brand-800 hover:text-white transition-colors"
        >
          {navIcons.logout}
          Log ud
        </button>
      </div>
    </aside>
  )
}
