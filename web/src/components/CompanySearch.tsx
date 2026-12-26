import { useEffect, useId, useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { getApiV1CompanyLookupOptions } from '../api/generated/@tanstack/react-query.gen'

/** Who the databehandleraftale is made with, as registered in the CVR register. */
export interface LegalParty {
  name: string
  cvr: string
}

const isCvr = (value: string) => /^\d{8}$/.test(value.replace(/\s/g, ''))
export const isLegalParty = (party: LegalParty) => !!party.name.trim() && isCvr(party.cvr)

interface CompanySearchProps {
  value: LegalParty
  onChange: (value: LegalParty) => void
  nameError?: string
  cvrError?: string
  autoFocus?: boolean
  /** Searched for right away, when we already know what the school is called. */
  initialText?: string
}

const inputClass =
  'w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent'
const linkClass = 'min-h-11 text-sm text-brand-700 underline hover:text-brand-800'

/**
 * One field that finds the school in the CVR register by name or number, so nobody has to know its legal
 * name. Typing both by hand is the way out when the register is down or doesn't have the school.
 */
export default function CompanySearch({
  value,
  onChange,
  nameError,
  cvrError,
  autoFocus,
  initialText = '',
}: CompanySearchProps) {
  const id = useId()
  const [manual, setManual] = useState(false)
  const [text, setText] = useState(initialText)
  const [query, setQuery] = useState('')

  // A number is only searched when it is complete.
  const typed = text.trim()
  const searchable = /^[\d\s]+$/.test(typed) ? isCvr(typed) : typed.length >= 3
  useEffect(() => {
    const t = setTimeout(() => setQuery(searchable ? typed : ''), 300)
    return () => clearTimeout(t)
  }, [typed, searchable])

  const {
    data: matches = [],
    isError,
    isFetching,
  } = useQuery({
    ...getApiV1CompanyLookupOptions({ query: { query } }),
    enabled: !!query,
    placeholderData: keepPreviousData,
    retry: false,
    staleTime: Infinity,
  })
  const settled = !!query && query === typed && !isFetching

  function openManual() {
    // Keep what they typed: it is usually the name.
    if (!value.name && !/\d/.test(typed)) onChange({ name: typed, cvr: value.cvr })
    setManual(true)
  }

  function searchAgain() {
    onChange({ name: '', cvr: '' })
    setManual(false)
  }

  if (manual) {
    const shownCvrError =
      cvrError ?? (value.cvr.trim() && !isCvr(value.cvr) ? 'Et CVR-nummer har 8 cifre.' : undefined)
    return (
      <div className="space-y-3">
        <div>
          <label htmlFor={`${id}-name`} className="block text-sm font-medium text-gray-700 mb-1">
            Navn i CVR-registret *
          </label>
          <input
            id={`${id}-name`}
            value={value.name}
            onChange={(e) => onChange({ ...value, name: e.target.value })}
            placeholder="Vores Friskole S/I"
            required
            maxLength={200}
            aria-invalid={!!nameError}
            aria-describedby={nameError ? `${id}-name-error` : undefined}
            data-testid="legal-name"
            className={inputClass}
          />
          {nameError && (
            <p id={`${id}-name-error`} className="mt-1 text-xs text-red-600">
              {nameError}
            </p>
          )}
        </div>
        <div>
          <label htmlFor={`${id}-cvr`} className="block text-sm font-medium text-gray-700 mb-1">
            CVR-nummer *
          </label>
          <input
            id={`${id}-cvr`}
            value={value.cvr}
            onChange={(e) => onChange({ ...value, cvr: e.target.value })}
            placeholder="12345678"
            required
            inputMode="numeric"
            maxLength={12}
            aria-invalid={!!shownCvrError}
            aria-describedby={shownCvrError ? `${id}-cvr-error` : undefined}
            data-testid="legal-cvr"
            className={inputClass}
          />
          {shownCvrError && (
            <p id={`${id}-cvr-error`} className="mt-1 text-xs text-red-600">
              {shownCvrError}
            </p>
          )}
        </div>
        <button type="button" onClick={searchAgain} className={linkClass}>
          Søg efter skolen i stedet
        </button>
      </div>
    )
  }

  if (isLegalParty(value)) {
    return (
      <div>
        <div
          className="rounded-lg border border-brand-200 bg-brand-50 px-3 py-2 flex items-center justify-between gap-3"
          data-testid="company-chosen"
        >
          <p className="min-w-0 text-sm text-gray-700">
            <strong className="block text-gray-900 break-words">{value.name}</strong>
            CVR {value.cvr}
          </p>
          <button
            type="button"
            onClick={searchAgain}
            data-testid="company-change"
            className={`shrink-0 ${linkClass}`}
          >
            Skift
          </button>
        </div>
        {(nameError ?? cvrError) && (
          <p className="mt-1 text-xs text-red-600">{nameError ?? cvrError}</p>
        )}
      </div>
    )
  }

  return (
    <div>
      <label htmlFor={`${id}-search`} className="block text-sm font-medium text-gray-700 mb-1">
        Find jeres skole *
      </label>
      <input
        id={`${id}-search`}
        type="search"
        value={text}
        onChange={(e) => setText(e.target.value)}
        onKeyDown={(e) => {
          if (e.key !== 'Enter') return
          // Enter picks the only match. It must never submit a half-filled form.
          e.preventDefault()
          if (settled && matches.length === 1) onChange(matches[0])
        }}
        placeholder="Skolens navn eller CVR-nummer"
        autoFocus={autoFocus}
        autoComplete="off"
        maxLength={100}
        aria-describedby={`${id}-hint`}
        data-testid="company-search"
        className={inputClass}
      />
      <p id={`${id}-hint`} className="mt-1 text-xs text-gray-500">
        Er I en folkeskole, så søg efter kommunen.
      </p>

      {!!query && matches.length > 0 && (
        <ul
          className="mt-2 border border-gray-200 rounded-lg divide-y divide-gray-100 overflow-hidden"
          data-testid="company-matches"
        >
          {matches.map((company) => (
            <li key={company.cvr}>
              <button
                type="button"
                onClick={() => onChange({ name: company.name, cvr: company.cvr })}
                data-testid="company-match"
                className="w-full min-h-11 px-3 py-2 text-left text-sm hover:bg-brand-50 focus:bg-brand-50 focus:outline-hidden"
              >
                <span className="block font-medium text-gray-900 break-words">{company.name}</span>
                <span className="block text-xs text-gray-600">
                  {company.address ?? `CVR ${company.cvr}`}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
      <p role="status" className="mt-2 text-sm text-gray-700 empty:hidden">
        {isError && query === typed
          ? 'Vi kan ikke søge lige nu.'
          : settled && matches.length === 0
            ? 'Vi fandt ikke skolen. Prøv en del af navnet eller CVR-nummeret.'
            : ''}
      </p>
      <button
        type="button"
        onClick={openManual}
        data-testid="company-manual"
        className={`text-left ${linkClass}`}
      >
        Kan du ikke finde skolen? Skriv selv
      </button>
    </div>
  )
}
