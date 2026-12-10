import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from '../../auth/useAuth'
import RoleSwitcher from '../RoleSwitcher'
import {
  buildNavBlocks,
  currentItem,
  isOnItem,
  type NavItem,
  navIcons,
  navTestId,
  tabLabel,
  useMobileTabs,
  useNavItems,
} from './navItems'
import { readRecentPages, recentPagesKey, rememberRecentPage } from './recentPages'
import { searchHitPath, searchKindLabel, useRecordSearch } from './recordSearch'
import { matchesSearch } from './search'

const MAX_RECENT = 3

/** Columns for the tabs plus Mere. A role can have fewer than four tabs (board without links). */
const gridCols: Record<number, string> = {
  0: 'grid-cols-1',
  1: 'grid-cols-2',
  2: 'grid-cols-3',
  3: 'grid-cols-4',
  4: 'grid-cols-5',
}

function tabTestId(to: string) {
  return `bottom-bar-tab${to.replace(/\//g, '-')}`
}

/** The pages Mere offers as "Senest besøgt": stored order, still visible, not a tab, not this page. */
function useRecentPages(pages: readonly NavItem[], tabs: readonly NavItem[], current?: NavItem) {
  const { actingAs, viewAs } = useAuth()
  const key = recentPagesKey(viewAs === 'default' ? (actingAs ?? 'none') : `view-${viewAs}`)
  const [stored, setStored] = useState<string[]>([])
  const currentTo = current?.to

  useEffect(() => {
    if (!key) return
    setStored(currentTo ? rememberRecentPage(key, currentTo) : readRecentPages(key))
  }, [key, currentTo])

  return useMemo(() => {
    const skip = new Set([currentTo, ...tabs.map((t) => t.to)])
    return stored
      .filter((to) => !skip.has(to))
      .flatMap((to) => pages.find((p) => p.to === to) ?? [])
      .slice(0, MAX_RECENT)
  }, [stored, pages, tabs, currentTo])
}

function SheetLink({ item, onNavigate }: { item: NavItem; onNavigate: () => void }) {
  return (
    <NavLink
      to={item.to}
      end={item.end}
      onClick={onNavigate}
      data-testid={navTestId(item.to)}
      className={({ isActive }) =>
        `flex items-center gap-3 min-h-11 px-3 rounded-lg text-[15px] transition-colors ${
          isActive
            ? 'bg-brand-50 text-brand-800 font-semibold'
            : 'text-gray-800 hover:bg-gray-50 active:bg-gray-100'
        }`
      }
    >
      <span className="shrink-0 text-gray-500">{item.icon}</span>
      <span className="min-w-0 truncate">{item.label}</span>
    </NavLink>
  )
}

interface MoreSheetProps {
  id: string
  items: NavItem[]
  footer: NavItem[]
  tabs: NavItem[]
  recent: NavItem[]
  onClose: (returnFocus: boolean) => void
}

/** Every page that isn't a tab, the account links, and a page search by the thumb. */
function MoreSheet({ id, items, footer, tabs, recent, onClose }: MoreSheetProps) {
  const { logout } = useAuth()
  const navigate = useNavigate()
  const [query, setQuery] = useState('')
  const dialogRef = useRef<HTMLDivElement>(null)
  const headingId = useId()

  // Into the sheet, not the search field: the keyboard would cover the list.
  useEffect(() => {
    dialogRef.current?.focus()
  }, [])

  useEffect(() => {
    function handleKeyDown(e: KeyboardEvent) {
      if (e.key === 'Escape') onClose(true)
    }
    document.addEventListener('keydown', handleKeyDown)
    return () => document.removeEventListener('keydown', handleKeyDown)
  }, [onClose])

  const tabTargets = new Set(tabs.map((t) => t.to))
  const blocks = buildNavBlocks(items.filter((item) => !tabTargets.has(item.to)))
  const hits = query.trim()
    ? [...items, ...footer].filter((item) => matchesSearch(item.label, query))
    : null
  const records = useRecordSearch(query)
  // Enter never opens a hit left over from earlier text.
  const firstRecord = records.pending ? undefined : records.hits[0]
  const firstTarget = hits?.[0]?.to ?? (firstRecord ? searchHitPath(firstRecord) : null)
  const closeAfterLink = () => onClose(false)
  const placeholder = records.enabled ? 'Søg efter side, klasse, elev …' : 'Søg efter en side'

  return (
    <>
      <button
        type="button"
        tabIndex={-1}
        aria-label="Luk Mere"
        className="fixed inset-x-0 top-0 bottom-bottombar z-40 bg-black/30 lg:hidden"
        onClick={() => onClose(true)}
      />
      <div
        ref={dialogRef}
        id={id}
        role="dialog"
        aria-labelledby={headingId}
        tabIndex={-1}
        data-testid="more-sheet"
        // Hides the superadmin's "Vis som" toolbar, which would cover the search field.
        data-more-sheet
        className="fixed inset-x-0 bottom-bottombar z-40 lg:hidden flex flex-col max-h-[85dvh] bg-white rounded-t-2xl shadow-xl focus:outline-hidden"
      >
        <h2 id={headingId} className="sr-only">
          Mere
        </h2>
        <div className="flex-1 min-h-0 overflow-y-auto overscroll-contain px-3 pt-3 pb-2">
          {hits ? (
            <>
              {hits.map((item) => (
                <SheetLink key={item.to} item={item} onNavigate={closeAfterLink} />
              ))}
              {!records.pending && records.hits.length > 0 && (
                <section aria-label="Klasser, personer og lokaler" data-testid="more-records">
                  {hits.length > 0 && <div className="mx-3 my-2 border-t border-gray-100" />}
                  {records.hits.map((hit) => (
                    <NavLink
                      key={`${hit.kind}-${hit.id}`}
                      to={searchHitPath(hit)}
                      onClick={closeAfterLink}
                      data-testid={`more-record-${hit.kind.toLowerCase()}`}
                      className="flex flex-col justify-center min-h-11 px-3 py-1 rounded-lg text-gray-800 hover:bg-gray-50 active:bg-gray-100"
                    >
                      <span className="text-[15px] truncate">{hit.label}</span>
                      <span className="text-xs text-gray-500 truncate">
                        {[searchKindLabel[hit.kind], hit.sublabel].filter(Boolean).join(' · ')}
                      </span>
                    </NavLink>
                  ))}
                </section>
              )}
              {hits.length === 0 && records.hits.length === 0 && !records.pending && (
                <p data-testid="more-search-empty" className="px-3 py-6 text-sm text-gray-500">
                  {records.failed
                    ? 'Kunne ikke søge i klasser og personer. Prøv igen.'
                    : records.active
                      ? 'Intet matcher'
                      : 'Ingen sider matcher'}
                </p>
              )}
            </>
          ) : (
            <>
              {recent.length > 0 && (
                <section aria-label="Senest besøgt" className="mb-2">
                  <h3 className="px-3 pb-1.5 text-xs font-semibold uppercase tracking-wide text-gray-500">
                    Senest besøgt
                  </h3>
                  <div className="flex flex-wrap gap-2 px-3">
                    {recent.map((item) => (
                      <NavLink
                        key={item.to}
                        to={item.to}
                        onClick={closeAfterLink}
                        data-testid="more-recent"
                        className="inline-flex items-center gap-1.5 min-h-9 px-3 rounded-full bg-brand-50 text-sm font-medium text-brand-800 hover:bg-brand-100 [&_svg]:size-4"
                      >
                        {item.icon}
                        {item.label}
                      </NavLink>
                    ))}
                  </div>
                </section>
              )}
              {blocks.map((block) =>
                block.kind === 'item' ? (
                  <SheetLink key={block.item.to} item={block.item} onNavigate={closeAfterLink} />
                ) : (
                  <section key={block.group} aria-labelledby={`${id}-${block.group}`}>
                    <h3
                      id={`${id}-${block.group}`}
                      className="px-3 pt-3 pb-1 text-xs font-semibold uppercase tracking-wide text-gray-500"
                    >
                      {block.group}
                    </h3>
                    {block.items.map((item) => (
                      <SheetLink key={item.to} item={item} onNavigate={closeAfterLink} />
                    ))}
                  </section>
                )
              )}
              <section aria-label="Konto" className="mt-3 pt-2 border-t border-gray-100">
                {footer.map((item) => (
                  <SheetLink key={item.to} item={item} onNavigate={closeAfterLink} />
                ))}
                <RoleSwitcher onDark={false} />
                <button
                  type="button"
                  onClick={logout}
                  data-testid="more-logout"
                  className="flex items-center gap-3 w-full min-h-11 px-3 rounded-lg text-[15px] text-gray-800 hover:bg-gray-50 active:bg-gray-100"
                >
                  <span className="shrink-0 text-gray-500">{navIcons.logout}</span>
                  Log ud
                </button>
              </section>
            </>
          )}
        </div>
        <div className="shrink-0 border-t border-gray-100 px-3 py-2.5">
          <label className="relative block">
            <span className="sr-only">{placeholder}</span>
            <span className="pointer-events-none absolute inset-y-0 left-3 flex items-center text-gray-400">
              <svg
                width="16"
                height="16"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
                aria-hidden="true"
              >
                <circle cx="11" cy="11" r="8" />
                <line x1="21" y1="21" x2="16.65" y2="16.65" />
              </svg>
            </span>
            <input
              type="search"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && firstTarget) {
                  e.preventDefault()
                  navigate(firstTarget)
                  onClose(false)
                }
              }}
              enterKeyHint="go"
              placeholder={placeholder}
              data-testid="more-search"
              className="w-full h-11 pl-9 pr-3 rounded-lg border border-gray-200 bg-gray-50 text-base text-gray-900 focus:bg-white focus:border-brand-500 focus:outline-hidden focus:ring-2 focus:ring-brand-500/30"
            />
          </label>
        </div>
      </div>
    </>
  )
}

/**
 * Phone and tablet navigation (below lg): four tabs for the role and Mere, a sheet with the rest.
 * `data-bottom-bar` sets --spacing-bottombar (index.css), which lifts fixed elements above it.
 */
export default function BottomBar() {
  const { items, footer } = useNavItems()
  const tabs = useMobileTabs(items)
  const { pathname } = useLocation()
  const pages = useMemo(() => [...items, ...footer], [items, footer])
  const current = currentItem(pathname, pages)
  const recent = useRecentPages(pages, tabs, current)
  const sheetId = useId()
  const moreRef = useRef<HTMLButtonElement>(null)

  // Links in the sheet and the tabs close it themselves; this covers the browser's back button.
  // Not keyed on the pathname: a tap on Mere while a lazy page loads would close it on arrival.
  const [open, setOpen] = useState(false)
  useEffect(() => {
    if (!open) return
    const onPopState = () => setOpen(false)
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [open])
  const onTab = tabs.some((tab) => isOnItem(pathname, tab))

  const close = (returnFocus: boolean) => {
    setOpen(false)
    if (returnFocus) moreRef.current?.focus()
  }

  return (
    <>
      {open && (
        <MoreSheet
          id={sheetId}
          items={items}
          footer={footer}
          tabs={tabs}
          recent={recent}
          onClose={close}
        />
      )}
      <nav
        aria-label="Hovedmenu"
        data-bottom-bar
        data-testid="bottom-bar"
        className="fixed inset-x-0 bottom-0 z-40 lg:hidden bg-white border-t border-gray-200 pb-[env(safe-area-inset-bottom)]"
      >
        <ul className={`grid h-16 ${gridCols[tabs.length] ?? 'grid-cols-5'}`}>
          {tabs.map((tab) => (
            <li key={tab.to} className="min-w-0">
              <NavLink
                to={tab.to}
                end={tab.end}
                onClick={() => setOpen(false)}
                data-testid={tabTestId(tab.to)}
                className={({ isActive }) =>
                  `flex h-full flex-col items-center justify-center gap-1 px-0.5 text-[11px] leading-tight [&_svg]:size-[22px] ${
                    isActive && !open ? 'text-brand-700 font-semibold' : 'text-gray-500'
                  }`
                }
              >
                {tab.icon}
                <span className="max-w-full truncate">{tabLabel(tab)}</span>
              </NavLink>
            </li>
          ))}
          <li className="min-w-0">
            <button
              ref={moreRef}
              type="button"
              onClick={() => (open ? close(true) : setOpen(true))}
              aria-expanded={open}
              aria-controls={open ? sheetId : undefined}
              aria-haspopup="dialog"
              data-testid="bottom-bar-more"
              className={`flex h-full w-full flex-col items-center justify-center gap-1 px-0.5 text-[11px] leading-tight ${
                open || !onTab ? 'text-brand-700 font-semibold' : 'text-gray-500'
              }`}
            >
              <svg
                width="22"
                height="22"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
                aria-hidden="true"
              >
                <circle cx="5" cy="12" r="1.5" />
                <circle cx="12" cy="12" r="1.5" />
                <circle cx="19" cy="12" r="1.5" />
              </svg>
              Mere
            </button>
          </li>
        </ul>
      </nav>
    </>
  )
}
