import { type ReactNode, useEffect, useId, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useAuth } from '../../auth/useAuth'
import type { SearchHitKind } from '../../api/generated/types.gen'
import { helpArticlePath } from './helpArticles'
import { type NavItem, navIcons } from './navItems'
import { useNavSearch } from './navSearch'
import { searchHitPath, searchKindLabel } from './recordSearch'

interface Option {
  key: string
  path: string
  label: string
  sublabel?: string
  icon?: ReactNode
  testId: string
  /** First option of the records or articles: a line above it. */
  startsSection?: boolean
}

const recordIcons: Record<SearchHitKind, ReactNode> = {
  Class: navIcons.people,
  Staff: navIcons.person,
  Room: navIcons.home,
  Student: navIcons.people,
}

/**
 * "Hvad vil du?" at the top of the laptop sidebar (task 90, phase 1): finds pages, also by other
 * words for them, klasser, medarbejdere, lokaler and elever, and (phase 2) help articles that answer
 * a question like "hvordan tilføjer jeg en ny lærer?". The field and its results stay
 * inside the sidebar, and long names wrap. Staff and admins only; phones search in Mere.
 */
export default function SidebarSearch({ pages }: { pages: readonly NavItem[] }) {
  const navigate = useNavigate()
  const { isAdmin } = useAuth()
  const [query, setQuery] = useState('')
  const [focused, setFocused] = useState(false)
  const [active, setActive] = useState(0)
  const inputRef = useRef<HTMLInputElement>(null)
  const inputId = useId()
  const listboxId = useId()
  const search = useNavSearch(query, pages)

  const options: Option[] = [
    ...search.pages.map((page) => ({
      key: `page-${page.to}`,
      path: page.to,
      label: page.label,
      icon: page.icon,
      testId: `sidebar-search-page${page.to.replace(/\//g, '-')}`,
    })),
    ...search.records.map((hit, i) => ({
      key: `${hit.kind}-${hit.id}`,
      startsSection: i === 0,
      path: searchHitPath(hit),
      label: hit.label,
      sublabel: [searchKindLabel[hit.kind], hit.sublabel].filter(Boolean).join(' · '),
      icon: recordIcons[hit.kind],
      testId: `sidebar-search-record-${hit.kind.toLowerCase()}`,
    })),
    ...search.articles.map((article, i) => ({
      key: `article-${article.slug}`,
      startsSection: i === 0,
      path: helpArticlePath(article.slug),
      label: article.title,
      sublabel: 'Sådan gør du',
      icon: navIcons.help,
      testId: `sidebar-search-article-${article.slug}`,
    })),
  ]
  const activeIndex = Math.min(active, options.length - 1)
  const open = focused && search.searching
  const optionId = (i: number) => `${listboxId}-${i}`

  useEffect(() => {
    if (open && activeIndex >= 0) {
      document.getElementById(optionId(activeIndex))?.scrollIntoView({ block: 'nearest' })
    }
  })

  // A superadmin previewing as admin may act as no role, or as parent or board: pages only then,
  // because the record search would run as that role.
  if (!search.recordsEnabled && !isAdmin) return null

  function go(path: string) {
    navigate(path)
    setQuery('')
    inputRef.current?.blur()
  }

  function onKeyDown(e: React.KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      if (options.length === 0) return
      e.preventDefault()
      const step = e.key === 'ArrowDown' ? 1 : -1
      setActive((activeIndex + step + options.length) % options.length)
    } else if (e.key === 'Enter') {
      const option = options[activeIndex]
      if (option) {
        e.preventDefault()
        go(option.path)
      }
    } else if (e.key === 'Escape') {
      e.preventDefault()
      if (query) setQuery('')
      else inputRef.current?.blur()
    }
  }

  return (
    <div className="relative z-50 px-3 pt-3 pb-3 border-b border-brand-700">
      <label htmlFor={inputId} className="block mb-1.5 text-sm font-bold text-white">
        Hvad vil du?
      </label>
      <div className="relative">
        <span className="pointer-events-none absolute inset-y-0 left-3 flex items-center text-gray-500">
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
          ref={inputRef}
          id={inputId}
          type="search"
          role="combobox"
          aria-expanded={open}
          aria-controls={listboxId}
          aria-autocomplete="list"
          aria-activedescendant={open && activeIndex >= 0 ? optionId(activeIndex) : undefined}
          autoComplete="off"
          value={query}
          onChange={(e) => {
            setQuery(e.target.value)
            setActive(0)
          }}
          onFocus={() => setFocused(true)}
          onBlur={() => setFocused(false)}
          onKeyDown={onKeyDown}
          placeholder={search.recordsEnabled ? 'Fx: 1.a, vikar, ferie' : 'Fx: vikar, ferie'}
          data-testid="sidebar-search"
          className="w-full h-10 pl-9 pr-3 rounded-lg border border-gray-300 bg-white text-sm text-gray-900 placeholder:text-gray-500 focus:border-brand-500 focus:outline-hidden focus:ring-2 focus:ring-brand-500/40"
        />
        <div
          hidden={!open}
          data-testid="sidebar-search-results"
          className="absolute inset-x-0 top-full mt-1.5 max-h-[min(35rem,calc(100dvh-9rem))] overflow-y-auto rounded-xl border border-gray-200 bg-white p-1 text-gray-900 shadow-xl"
        >
          <div id={listboxId} role="listbox" aria-label="Resultater">
            {options.map((option, i) => (
              <div
                key={option.key}
                id={optionId(i)}
                role="option"
                tabIndex={-1}
                aria-selected={i === activeIndex}
                data-testid={option.testId}
                // Keeps focus in the field, so the list doesn't close before the click lands.
                onMouseDown={(e) => e.preventDefault()}
                onMouseMove={() => i !== activeIndex && setActive(i)}
                onClick={() => go(option.path)}
                className={`flex items-center gap-2.5 min-h-11 px-2 py-1.5 rounded-lg cursor-pointer ${
                  option.startsSection && i > 0 ? 'mt-2 border-t border-gray-100 pt-2.5' : ''
                } ${i === activeIndex ? 'bg-brand-50 text-brand-900' : 'text-gray-800'}`}
              >
                {option.icon && <span className="shrink-0 text-gray-500">{option.icon}</span>}
                <span className="min-w-0 flex-1">
                  <span className="block text-sm wrap-break-word">{option.label}</span>
                  {option.sublabel && (
                    <span className="block text-xs text-gray-500 wrap-break-word">
                      {option.sublabel}
                    </span>
                  )}
                </span>
              </div>
            ))}
          </div>
          {options.length === 0 && (
            <p
              role="status"
              data-testid={search.pending ? 'sidebar-search-pending' : 'sidebar-search-empty'}
              className="px-3 py-4 text-sm text-gray-600"
            >
              {search.pending ? 'Søger …' : search.emptyText}
            </p>
          )}
        </div>
      </div>
    </div>
  )
}
