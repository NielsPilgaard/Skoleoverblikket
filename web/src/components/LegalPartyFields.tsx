import { useId } from 'react'

export const isCvr = (value: string) => /^\d{8}$/.test(value.replace(/\s/g, ''))

interface LegalPartyFieldsProps {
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
  legalName,
  onLegalNameChange,
  legalNameError,
  cvr,
  onCvrChange,
  cvrError,
}: LegalPartyFieldsProps) {
  const id = useId()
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
            onChange={(e) => onLegalNameChange(e.target.value)}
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
            onChange={(e) => onCvrChange(e.target.value)}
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
    </div>
  )
}
