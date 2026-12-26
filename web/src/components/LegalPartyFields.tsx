import { useId, useState } from 'react'
import { getApiV1CompanyLookup } from '../api/generated/sdk.gen'
import type { CompanyDto } from '../api/generated/types.gen'

export const isCvr = (value: string) => /^\d{8}$/.test(value.replace(/\s/g, ''))

interface LegalPartyFieldsProps {
  /** What to search for when the fields are empty. */
  schoolName?: string
  legalName: string
  onLegalNameChange: (value: string) => void
  legalNameError?: string
  cvr: string
  onCvrChange: (value: string) => void
  cvrError?: string
}

const inputClass =
  'w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent'

/** Who the databehandleraftale is made with. Used at signup and when an admin accepts a new version. */
export default function LegalPartyFields({
  schoolName = '',
  legalName,
  onLegalNameChange,
  legalNameError,
  cvr,
  onCvrChange,
  cvrError,
}: LegalPartyFieldsProps) {
  const id = useId()
  const [searching, setSearching] = useState(false)
  const [found, setFound] = useState<CompanyDto>()
  const [message, setMessage] = useState<string>()
  const [nameEditedLast, setNameEditedLast] = useState(false)

  async function findCompany() {
    setFound(undefined)
    setMessage(undefined)
    // A corrected name wins over the number that belonged to the old one.
    const byName = nameEditedLast && legalName.trim()
    const query = isCvr(cvr) && !byName ? cvr : legalName.trim() || schoolName.trim()
    if (query.length < 2) {
      setMessage('Skriv skolens navn eller CVR-nummer først.')
      return
    }

    setSearching(true)
    try {
      const { data, response } = await getApiV1CompanyLookup({
        query: { query: query.slice(0, 100) },
      })
      if (data) {
        setFound(data)
      } else if (response?.status === 404) {
        setMessage('Vi fandt ikke skolen. Skriv navn og CVR-nummer selv.')
      } else {
        setMessage('Vi kan ikke søge lige nu. Skriv navn og CVR-nummer selv.')
      }
    } catch {
      setMessage('Vi kan ikke søge lige nu. Skriv navn og CVR-nummer selv.')
    } finally {
      setSearching(false)
    }
  }

  function applyFound(company: CompanyDto) {
    onLegalNameChange(company.name)
    onCvrChange(company.cvr)
    setNameEditedLast(false)
    setFound(undefined)
  }

  const shownCvrError =
    cvrError ?? (cvr.trim() && !isCvr(cvr) ? 'Et CVR-nummer har 8 cifre.' : undefined)

  return (
    <div className="space-y-3">
      <div className="grid grid-cols-1 sm:grid-cols-[1fr_9rem] gap-3">
        <div>
          <label htmlFor={`${id}-name`} className="block text-sm font-medium text-gray-700 mb-1">
            Navn i CVR-registret *
          </label>
          <input
            id={`${id}-name`}
            value={legalName}
            onChange={(e) => {
              onLegalNameChange(e.target.value)
              setNameEditedLast(true)
            }}
            placeholder="Vores Friskole S/I"
            required
            maxLength={200}
            aria-invalid={!!legalNameError}
            aria-describedby={`${id}-hint`}
            data-testid="legal-name"
            className={inputClass}
          />
          {legalNameError && <p className="mt-1 text-xs text-red-600">{legalNameError}</p>}
        </div>
        <div>
          <label htmlFor={`${id}-cvr`} className="block text-sm font-medium text-gray-700 mb-1">
            CVR-nummer *
          </label>
          <input
            id={`${id}-cvr`}
            value={cvr}
            onChange={(e) => {
              onCvrChange(e.target.value)
              setNameEditedLast(false)
            }}
            placeholder="12345678"
            required
            inputMode="numeric"
            maxLength={12}
            aria-invalid={!!shownCvrError}
            aria-describedby={`${id}-hint${shownCvrError ? ` ${id}-cvr-error` : ''}`}
            data-testid="legal-cvr"
            className={inputClass}
          />
          {shownCvrError && (
            <p
              id={`${id}-cvr-error`}
              className="mt-1 text-xs text-red-600"
              data-testid="legal-cvr-error"
            >
              {shownCvrError}
            </p>
          )}
        </div>
      </div>
      <p id={`${id}-hint`} className="text-xs text-gray-500">
        Står på skolens fakturaer. Er I en folkeskole, så skriv kommunens navn og CVR-nummer.
      </p>
      <button
        type="button"
        onClick={findCompany}
        disabled={searching}
        data-testid="legal-lookup"
        className="w-full sm:w-auto px-3 py-2 text-sm font-medium border border-gray-300 rounded-lg text-gray-700 hover:bg-gray-50 disabled:opacity-50 transition-colors"
      >
        {searching ? 'Søger…' : 'Find i CVR-registret'}
      </button>
      <div aria-live="polite">
        {message && (
          <p className="text-sm text-gray-700" data-testid="legal-lookup-message">
            {message}
          </p>
        )}
        {found && (
          <div
            className="rounded-lg border border-brand-200 bg-brand-50 p-3 text-sm text-gray-700 space-y-2"
            data-testid="legal-lookup-result"
          >
            <p>
              Er det jer? <strong>{found.name}</strong>, CVR {found.cvr}
              {found.address && `, ${found.address}`}
            </p>
            <button
              type="button"
              onClick={() => applyFound(found)}
              data-testid="legal-lookup-use"
              className="px-3 py-1.5 text-sm font-semibold bg-brand-700 text-white rounded-lg hover:bg-brand-800 transition-colors"
            >
              Ja, brug den
            </button>
            <p className="text-xs text-gray-500">
              Hvis ikke, så skriv navn og CVR-nummer selv, eller ret navnet og søg igen.
            </p>
          </div>
        )}
      </div>
    </div>
  )
}
