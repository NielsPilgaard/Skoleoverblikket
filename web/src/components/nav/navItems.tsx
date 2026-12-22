import { useMemo } from 'react'
import type { ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import {
  getApiV1ExternalLinksOptions,
  getApiV1SchoolsOnboardingStatusOptions,
} from '../../api/generated/@tanstack/react-query.gen'
import { useAuth } from '../../auth/useAuth'
import { useSubscription } from '../../hooks/useSubscription'
import { pageKeywords } from './pageKeywords'

export interface NavItem {
  to: string
  label: string
  icon: ReactNode
  order: number
  group?: string
  adminOnly?: boolean
  parentOnly?: boolean
  boardOnly?: boolean
  /** Paid add-on the school must have active for the item to show. */
  module?: 'parent' | 'board'
  /** Alternate target for non-admin staff. When set, the item also shows for staff. */
  staffTo?: string
  /** Label shown to non-admin staff when it differs from the admin label. */
  staffLabel?: string
  /** Hidden from non-admins while the school has no links for them (admins add links there). */
  hideWhenNoLinks?: boolean
  /** Sidebar footer link (account and settings), not part of the grouped nav. */
  footer?: boolean
  /** Active only on this exact path, not on its subpaths. */
  end?: boolean
  /** Other words people search for this page by (pageKeywords.ts). */
  keywords?: readonly string[]
}

/** A nav icon: 24×24 stroked SVG contents at 18 px. The bottom bar scales it with CSS. */
function icon(children: ReactNode) {
  return (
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
      {children}
    </svg>
  )
}

const icons = {
  help: icon(
    <>
      <circle cx="12" cy="12" r="10" />
      <path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3" />
      <line x1="12" y1="17" x2="12.01" y2="17" />
    </>
  ),
  grid: icon(
    <>
      <rect x="3" y="3" width="7" height="7" />
      <rect x="14" y="3" width="7" height="7" />
      <rect x="14" y="14" width="7" height="7" />
      <rect x="3" y="14" width="7" height="7" />
    </>
  ),
  people: icon(
    <>
      <path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" />
      <circle cx="9" cy="7" r="4" />
      <path d="M23 21v-2a4 4 0 0 0-3-3.87" />
      <path d="M16 3.13a4 4 0 0 1 0 7.75" />
    </>
  ),
  person: icon(
    <>
      <path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2" />
      <circle cx="12" cy="7" r="4" />
    </>
  ),
  check: icon(
    <>
      <path d="M22 11.08V12a10 10 0 1 1-5.93-9.14" />
      <polyline points="22 4 12 14.01 9 11.01" />
    </>
  ),
  calendar: icon(
    <>
      <rect x="3" y="4" width="18" height="18" rx="2" />
      <line x1="16" y1="2" x2="16" y2="6" />
      <line x1="8" y1="2" x2="8" y2="6" />
      <line x1="3" y1="10" x2="21" y2="10" />
    </>
  ),
  schedule: icon(
    <>
      <rect x="3" y="4" width="18" height="18" rx="2" />
      <line x1="16" y1="2" x2="16" y2="6" />
      <line x1="8" y1="2" x2="8" y2="6" />
      <line x1="3" y1="10" x2="21" y2="10" />
      <line x1="8" y1="14" x2="16" y2="14" />
      <line x1="8" y1="18" x2="13" y2="18" />
    </>
  ),
  vacation: icon(
    <>
      <rect x="3" y="4" width="18" height="18" rx="2" />
      <line x1="16" y1="2" x2="16" y2="6" />
      <line x1="8" y1="2" x2="8" y2="6" />
      <line x1="3" y1="10" x2="21" y2="10" />
      <path d="M8 14h.01M12 14h.01M16 14h.01M8 18h.01M12 18h.01" />
    </>
  ),
  clock: icon(
    <>
      <circle cx="12" cy="12" r="10" />
      <polyline points="12 6 12 12 16 14" />
    </>
  ),
  rollover: icon(
    <>
      <path d="M23 4v6h-6" />
      <path d="M1 20v-6h6" />
      <path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15" />
    </>
  ),
  substitute: icon(
    <>
      <path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2" />
      <circle cx="9" cy="7" r="4" />
      <polyline points="16 11 18 13 22 9" />
    </>
  ),
  book: icon(
    <>
      <path d="M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z" />
      <path d="M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z" />
    </>
  ),
  home: icon(
    <>
      <path d="M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" />
      <polyline points="9 22 9 12 15 12 15 22" />
    </>
  ),
  parent: icon(
    <>
      <path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2" />
      <circle cx="12" cy="7" r="4" />
      <path d="M12 11v4" />
      <path d="M9 14h6" />
    </>
  ),
  board: icon(
    <>
      <circle cx="5" cy="9" r="2.5" />
      <circle cx="12" cy="7" r="2.5" />
      <circle cx="19" cy="9" r="2.5" />
      <path d="M1 20v-1.5A3.5 3.5 0 0 1 4.5 15h1" />
      <path d="M8 20v-2a4 4 0 0 1 8 0v2" />
      <path d="M23 20v-1.5a3.5 3.5 0 0 0-3.5-3.5h-1" />
    </>
  ),
  upload: icon(
    <>
      <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" />
      <polyline points="17 8 12 3 7 8" />
      <line x1="12" y1="3" x2="12" y2="15" />
    </>
  ),
  download: icon(
    <>
      <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" />
      <polyline points="7 10 12 15 17 10" />
      <line x1="12" y1="15" x2="12" y2="3" />
    </>
  ),
  folder: icon(
    <path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z" />
  ),
  list: icon(
    <>
      <line x1="8" y1="6" x2="21" y2="6" />
      <line x1="8" y1="12" x2="21" y2="12" />
      <line x1="8" y1="18" x2="21" y2="18" />
      <line x1="3" y1="6" x2="3.01" y2="6" />
      <line x1="3" y1="12" x2="3.01" y2="12" />
      <line x1="3" y1="18" x2="3.01" y2="18" />
    </>
  ),
  alert: icon(
    <>
      <circle cx="12" cy="12" r="10" />
      <line x1="12" y1="8" x2="12" y2="12" />
      <line x1="12" y1="16" x2="12.01" y2="16" />
    </>
  ),
  chat: icon(
    <>
      <path d="M17 8h2a2 2 0 0 1 2 2v10l-3-3h-8a2 2 0 0 1-2-2v-1" />
      <path d="M14 3H5a2 2 0 0 0-2 2v9l3-3h8a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2z" />
    </>
  ),
  note: icon(<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" />),
  mail: icon(
    <>
      <path d="M4 4h16c1.1 0 2 .9 2 2v12c0 1.1-.9 2-2 2H4c-1.1 0-2-.9-2-2V6c0-1.1.9-2 2-2z" />
      <polyline points="22,6 12,13 2,6" />
    </>
  ),
  link: icon(
    <>
      <path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71" />
      <path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" />
    </>
  ),
  star: icon(
    <polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2" />
  ),
  card: icon(
    <>
      <rect x="1" y="4" width="22" height="16" rx="2" ry="2" />
      <line x1="1" y1="10" x2="23" y2="10" />
    </>
  ),
  settings: icon(
    <>
      <circle cx="12" cy="12" r="3" />
      <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 4.68 15a1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.68a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z" />
    </>
  ),
  bell: icon(
    <>
      <path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9" />
      <path d="M13.73 21a2 2 0 0 1-3.46 0" />
    </>
  ),
  logout: icon(
    <>
      <path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4" />
      <polyline points="16 17 21 12 16 7" />
      <line x1="21" y1="12" x2="9" y2="12" />
    </>
  ),
} as const

export const navIcons = icons

/**
 * Single source of truth for the sidebar and the phone's bottom bar. Each item's `group` and
 * `order` fully determine where it renders — array position doesn't matter.
 * Group order is: order of first item (by `order`) belonging to that group.
 * `as const` keeps each `to` as a literal so `SidebarRoute` can list them (see content/features.tsx).
 */
const navItemDefinitions = [
  { to: '/dashboard', label: 'Oversigt', staffTo: '/mig/oversigt', order: 0, icon: icons.grid },
  { to: '/klasser', label: 'Klasser', group: 'Planlægning', order: 10, icon: icons.people },
  {
    to: '/staa-maal-med',
    label: 'Stå mål med',
    adminOnly: true,
    module: 'board',
    group: 'Planlægning',
    order: 11,
    icon: icons.check,
  },
  { to: '/kalender', label: 'Kalender', group: 'Planlægning', order: 12, icon: icons.calendar },
  { to: '/mig/skema', label: 'Mit skema', group: 'Planlægning', order: 13, icon: icons.schedule },
  { to: '/sfo', label: 'SFO', adminOnly: true, group: 'Planlægning', order: 14, icon: icons.clock },
  {
    to: '/ferieindmelding',
    label: 'Ferietilmelding',
    adminOnly: true,
    group: 'Planlægning',
    order: 15,
    icon: icons.vacation,
  },
  {
    to: '/aarsrul',
    label: 'Årsrul',
    adminOnly: true,
    group: 'Planlægning',
    order: 16,
    icon: icons.rollover,
  },
  {
    to: '/medarbejdere',
    label: 'Medarbejdere',
    adminOnly: true,
    group: 'Stamdata',
    order: 20,
    icon: icons.person,
  },
  {
    to: '/vikardaekning',
    label: 'Vikardækning',
    staffTo: '/mig/fravaer',
    staffLabel: 'Mit fravær',
    group: 'Planlægning',
    order: 13.5,
    icon: icons.substitute,
  },
  { to: '/fag', label: 'Fag', group: 'Stamdata', order: 21, icon: icons.book },
  { to: '/lokaler', label: 'Lokaler', group: 'Stamdata', order: 22, icon: icons.home },
  {
    to: '/elever',
    label: 'Elever',
    adminOnly: true,
    module: 'parent',
    group: 'Stamdata',
    order: 23,
    icon: icons.people,
  },
  {
    to: '/foraeldre',
    label: 'Forældre',
    adminOnly: true,
    module: 'parent',
    group: 'Stamdata',
    order: 24,
    icon: icons.parent,
  },
  {
    to: '/bestyrelsesmedlemmer',
    label: 'Bestyrelse',
    adminOnly: true,
    module: 'board',
    group: 'Stamdata',
    order: 24.5,
    icon: icons.board,
  },
  {
    to: '/import',
    label: 'Importer data',
    adminOnly: true,
    group: 'Stamdata',
    order: 25,
    icon: icons.upload,
  },
  { to: '/filer', label: 'Filer', group: 'Filer & Eksport', order: 40, icon: icons.folder },
  {
    to: '/eksporter',
    label: 'Eksporter',
    adminOnly: true,
    group: 'Filer & Eksport',
    order: 41,
    icon: icons.download,
  },
  {
    to: '/bestyrelse/oversigt',
    label: 'Oversigt',
    boardOnly: true,
    group: 'Bestyrelse',
    order: 50,
    icon: icons.grid,
  },
  {
    to: '/bestyrelse/filer',
    label: 'Filer',
    boardOnly: true,
    group: 'Bestyrelse',
    order: 51,
    icon: icons.folder,
  },
  {
    to: '/bestyrelse/staa-maal-med',
    label: 'Stå mål med',
    boardOnly: true,
    group: 'Bestyrelse',
    order: 52,
    icon: icons.check,
  },
  {
    to: '/foraeldrevisning/skema',
    label: 'Skema',
    parentOnly: true,
    order: 60,
    icon: icons.schedule,
  },
  {
    to: '/foraeldrevisning/kalender',
    label: 'Kalender',
    parentOnly: true,
    order: 61,
    icon: icons.calendar,
  },
  {
    to: '/foraeldrevisning/ugeplan',
    label: 'Ugeplan',
    parentOnly: true,
    order: 62,
    icon: icons.list,
  },
  {
    to: '/foraeldrevisning/kontakt',
    label: 'Kontakter',
    parentOnly: true,
    order: 63,
    icon: icons.people,
  },
  {
    to: '/foraeldrevisning/ferieindmelding',
    label: 'Ferietilmelding',
    parentOnly: true,
    order: 64,
    icon: icons.vacation,
  },
  {
    to: '/foraeldrevisning/fravaer',
    label: 'Fravær',
    parentOnly: true,
    group: 'Kontakt',
    order: 70,
    icon: icons.alert,
  },
  {
    to: '/klassechat',
    label: 'Klassechat',
    parentOnly: true,
    module: 'parent',
    group: 'Kontakt',
    order: 70.5,
    icon: icons.chat,
  },
  {
    to: '/foraeldrevisning/kontaktbog',
    label: 'Kontaktbog',
    parentOnly: true,
    group: 'Kontakt',
    order: 71,
    icon: icons.note,
  },
  {
    to: '/fravaer',
    label: 'Fravær',
    module: 'parent',
    group: 'Kontakt',
    order: 30,
    icon: icons.alert,
  },
  {
    to: '/kontaktbog',
    label: 'Kontaktbog',
    module: 'parent',
    group: 'Kontakt',
    order: 31,
    icon: icons.note,
  },
  {
    to: '/klassechat',
    label: 'Klassechat',
    module: 'parent',
    group: 'Kontakt',
    order: 31.5,
    icon: icons.chat,
  },
  {
    to: '/beskeder',
    label: 'Beskeder',
    module: 'parent',
    group: 'Kontakt',
    order: 32,
    icon: icons.mail,
  },
  {
    to: '/beskeder',
    label: 'Beskeder',
    parentOnly: true,
    module: 'parent',
    group: 'Kontakt',
    order: 74,
    icon: icons.mail,
  },
  {
    to: '/links',
    label: 'Links',
    hideWhenNoLinks: true,
    group: 'Filer & Eksport',
    order: 42,
    icon: icons.link,
  },
  {
    to: '/bestyrelse/links',
    label: 'Links',
    boardOnly: true,
    hideWhenNoLinks: true,
    group: 'Bestyrelse',
    order: 53,
    icon: icons.link,
  },
  {
    to: '/foraeldrevisning/links',
    label: 'Links',
    parentOnly: true,
    hideWhenNoLinks: true,
    order: 65,
    icon: icons.link,
  },
] as const satisfies readonly NavItem[]

/** Every sidebar target. content/features.tsx must map each one, so a new page can't skip the landing page unnoticed. */
export type SidebarRoute =
  | (typeof navItemDefinitions)[number]['to']
  | Extract<(typeof navItemDefinitions)[number], { staffTo: string }>['staffTo']

/** Account and settings links, at the bottom of the sidebar and of Mere. `/setup` shows only until the setup guide is done. */
const footerItemDefinitions = [
  { to: '/setup', label: 'Opsætningsguide', adminOnly: true, order: 0, icon: icons.star },
  { to: '/abonnement', label: 'Abonnement', adminOnly: true, order: 1, icon: icons.card },
  {
    to: '/indstillinger',
    label: 'Indstillinger',
    adminOnly: true,
    end: true,
    order: 2,
    icon: icons.settings,
  },
  {
    to: '/indstillinger/notifikationer',
    label: 'Notifikationsindstillinger',
    order: 3,
    icon: icons.bell,
  },
  {
    to: '/foraeldrevisning/profil',
    label: 'Min profil',
    parentOnly: true,
    order: 4,
    icon: icons.person,
  },
  { to: '/min-konto', label: 'Min konto', order: 5, icon: icons.person },
] as const satisfies readonly NavItem[]

/** Every footer target. */
export type FooterRoute = (typeof footerItemDefinitions)[number]['to']

const footerItems: readonly NavItem[] = footerItemDefinitions.map((item) => ({
  ...item,
  footer: true,
}))

export type NavBlock =
  | { kind: 'item'; item: NavItem }
  | { kind: 'group'; group: string; items: NavItem[] }

/** Groups items by `group`, sorts groups and in-group items by `order`. Ungrouped items stay standalone blocks. */
export function buildNavBlocks(items: NavItem[]): NavBlock[] {
  const groupOrder = new Map<string, number>()
  for (const item of items) {
    if (item.group != null && !groupOrder.has(item.group)) {
      groupOrder.set(item.group, item.order)
    }
  }

  const blocks: NavBlock[] = []
  const groupBlocks = new Map<string, Extract<NavBlock, { kind: 'group' }>>()

  for (const item of items) {
    if (item.group == null) {
      blocks.push({ kind: 'item', item })
      continue
    }
    let block = groupBlocks.get(item.group)
    if (!block) {
      block = { kind: 'group', group: item.group, items: [] }
      groupBlocks.set(item.group, block)
      blocks.push(block)
    }
    block.items.push(item)
  }

  for (const block of blocks) {
    if (block.kind === 'group') {
      block.items.sort((a, b) => a.order - b.order)
    }
  }

  blocks.sort((a, b) => {
    const orderA = a.kind === 'item' ? a.item.order : (groupOrder.get(a.group) ?? 0)
    const orderB = b.kind === 'item' ? b.item.order : (groupOrder.get(b.group) ?? 0)
    return orderA - orderB
  })

  return blocks
}

/** `data-testid` of a nav link, e.g. `nav-link-mig-skema`. */
export function navTestId(to: string) {
  return `nav-link${to.replace(/\//g, '-')}`
}

/** True when `pathname` is the item's page or, unless `end`, one of its subpages. */
export function isOnItem(pathname: string, item: Pick<NavItem, 'to' | 'end'>) {
  return pathname === item.to || (!item.end && pathname.startsWith(`${item.to}/`))
}

/** The item the user is on: the longest `to` that matches, so /indstillinger/notifikationer isn't /indstillinger. */
export function currentItem(pathname: string, items: readonly NavItem[]): NavItem | undefined {
  let best: NavItem | undefined
  for (const item of items) {
    if (isOnItem(pathname, item) && (!best || item.to.length > best.to.length)) best = item
  }
  return best
}

function withKeywords(item: NavItem): NavItem {
  const keywords = pageKeywords[item.to as SidebarRoute | FooterRoute]
  return keywords ? { ...item, keywords } : item
}

/** The nav items this person sees, as the sidebar shows them, and the footer links. */
export function useNavItems(): { items: NavItem[]; footer: NavItem[] } {
  const { isAdmin, isParent, isBoard } = useAuth()
  const { hasParentModule, hasBoardModule } = useSubscription()
  const { data: onboarding } = useQuery({
    ...getApiV1SchoolsOnboardingStatusOptions(),
    enabled: isAdmin,
    retry: false,
    staleTime: 0,
  })
  const { data: links } = useQuery({
    ...getApiV1ExternalLinksOptions(),
    enabled: !isAdmin,
  })
  const hasLinks = (links?.length ?? 0) > 0
  const wizardDone =
    onboarding != null &&
    (onboarding.staffCount ?? 0) > 0 &&
    (onboarding.classCount ?? 0) > 0 &&
    (onboarding.roomCount ?? 0) > 0

  // Items with `staffTo` render for admin AND staff, each pointing at their own
  // landing page; everything else keeps the existing adminOnly semantics.
  const items = useMemo(
    () =>
      (navItemDefinitions as readonly NavItem[])
        .filter((item) => {
          if (item.hideWhenNoLinks && !isAdmin && !hasLinks) return false
          if (isBoard) return item.boardOnly === true
          if (item.boardOnly) return false
          if (isParent) return item.parentOnly === true
          if (item.parentOnly) return false
          // Admin-only pages (Elever, Forældre, Bestyrelse) stay visible without their module:
          // the API keeps reads and deletes open, and each page explains what is off.
          const moduleOff =
            (item.module === 'parent' && !hasParentModule) ||
            (item.module === 'board' && !hasBoardModule)
          if (moduleOff && !(item.adminOnly && isAdmin)) return false
          if (item.staffTo) return true
          return !item.adminOnly || isAdmin
        })
        .map((item) =>
          item.staffTo && !isAdmin
            ? { ...item, to: item.staffTo, label: item.staffLabel ?? item.label }
            : item
        )
        .map(withKeywords),
    [isAdmin, isParent, isBoard, hasParentModule, hasBoardModule, hasLinks]
  )

  const footer = useMemo(
    () =>
      footerItems
        .filter((item) => {
          if (item.to === '/setup' && wizardDone) return false
          if (item.adminOnly) return isAdmin
          if (item.parentOnly) return isParent
          return true
        })
        .map(withKeywords),
    [isAdmin, isParent, wizardDone]
  )

  return { items, footer }
}

type TabRole = 'admin' | 'staff' | 'parent' | 'board'

/**
 * The phone's bottom-bar tabs per role (task 86). Each slot lists targets in order of preference:
 * the first one this person's sidebar shows wins, so a later entry is the fallback when a module
 * is off. A slot with no visible target is left out, never shown as a page the sidebar hides.
 */
const mobileTabs: Record<TabRole, readonly (readonly SidebarRoute[])[]> = {
  admin: [['/dashboard'], ['/vikardaekning'], ['/kalender'], ['/beskeder', '/klasser']],
  // Class fremmøde is daily work; own sick reporting is rare, so it is only the fallback.
  staff: [['/mig/oversigt'], ['/mig/skema'], ['/fravaer', '/mig/fravaer'], ['/kalender']],
  parent: [
    ['/foraeldrevisning/ugeplan'],
    ['/foraeldrevisning/kalender'],
    ['/beskeder', '/foraeldrevisning/fravaer'],
    ['/foraeldrevisning/kontakt'],
  ],
  board: [
    ['/bestyrelse/oversigt'],
    ['/bestyrelse/filer'],
    ['/bestyrelse/staa-maal-med'],
    ['/bestyrelse/links'],
  ],
}

/** Labels too long for a fifth of a 360 px phone. */
const shortLabels: Partial<Record<SidebarRoute, string>> = {
  '/vikardaekning': 'Vikar',
  '/mig/fravaer': 'Fravær',
}

export function tabLabel(item: NavItem) {
  return shortLabels[item.to as SidebarRoute] ?? item.label
}

/** The bottom-bar tabs for the role this person acts as, picked from their visible nav items. */
export function useMobileTabs(items: readonly NavItem[]): NavItem[] {
  const { isAdmin, isParent, isBoard } = useAuth()
  const role: TabRole = isBoard ? 'board' : isParent ? 'parent' : isAdmin ? 'admin' : 'staff'
  return useMemo(
    () =>
      mobileTabs[role].flatMap((slot) => {
        const hit = slot
          .map((to) => items.find((item) => item.to === to))
          .find((item) => item != null)
        return hit ? [hit] : []
      }),
    [role, items]
  )
}
