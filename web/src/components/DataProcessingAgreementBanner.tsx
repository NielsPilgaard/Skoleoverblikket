import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getApiV1DataProcessingAgreementOptions,
  getApiV1DataProcessingAgreementQueryKey,
  postApiV1DataProcessingAgreementAcceptanceMutation,
} from '../api/generated/@tanstack/react-query.gen'
import { useAuth } from '../auth/useAuth'
import { DPA_VERSION } from '../content/dataProcessing'
import { problemDetail } from '../lib/problem'
import AgreementLinks from './AgreementLinks'
import LegalPartyFields, { isCvr } from './LegalPartyFields'
import { Modal } from './Modal'
import { useSchoolBrand } from './nav/useSchoolBrand'

/**
 * Asks admins to accept the databehandleraftale and handelsbetingelserne until the school has
 * accepted the current version.
 */
export default function DataProcessingAgreementBanner() {
  const { isAdmin, isSuperAdmin } = useAuth()
  const { name: schoolName } = useSchoolBrand()
  const qc = useQueryClient()
  const enabled = isAdmin && !isSuperAdmin
  const { data } = useQuery({ ...getApiV1DataProcessingAgreementOptions(), enabled })
  const [open, setOpen] = useState(false)
  // Undefined until the admin types, so what the school gave last time is filled in.
  const [typedName, setLegalName] = useState<string>()
  const [typedCvr, setCvr] = useState<string>()

  const accept = useMutation({
    ...postApiV1DataProcessingAgreementAcceptanceMutation(),
    onSuccess: () => {
      setOpen(false)
      return qc.invalidateQueries({ queryKey: getApiV1DataProcessingAgreementQueryKey() })
    },
  })

  if (!enabled || !data || data.acceptedCurrentVersion) return null

  const updated = data.acceptedVersion != null
  const legalName = typedName ?? data.legalName ?? ''
  const cvr = typedCvr ?? data.cvr ?? ''

  return (
    <div
      className="bg-amber-50 border-b border-amber-200 text-amber-900 px-4 py-2.5 flex flex-col sm:flex-row sm:items-center justify-between gap-2 sm:gap-4 shrink-0"
      data-testid="dpa-banner"
    >
      <p className="text-sm">
        {updated
          ? 'Databehandleraftalen er opdateret, og der er kommet handelsbetingelser. Læs dem, og acceptér på vegne af skolen.'
          : 'Skolen mangler at acceptere databehandleraftalen, som GDPR kræver, når vi behandler skolens data.'}
      </p>
      <button
        type="button"
        onClick={() => setOpen(true)}
        data-testid="dpa-open"
        className="shrink-0 px-3 py-1.5 text-xs font-semibold bg-brand-700 text-white rounded-lg hover:bg-brand-800 transition-colors"
      >
        Læs og acceptér
      </button>

      <Modal isOpen={open} onClose={() => setOpen(false)} title="Acceptér på vegne af skolen">
        <form
          className="px-6 py-5 space-y-4 max-h-[75dvh] overflow-y-auto text-gray-700"
          onSubmit={(e) => {
            e.preventDefault()
            accept.mutate({ body: { version: DPA_VERSION, legalName, cvr } })
          }}
        >
          <p className="text-sm">
            Læs <AgreementLinks />.
          </p>
          <LegalPartyFields
            schoolName={schoolName}
            legalName={legalName}
            onLegalNameChange={setLegalName}
            cvr={cvr}
            onCvrChange={setCvr}
          />
          {accept.isError && (
            <p className="text-sm text-red-700" role="alert">
              {problemDetail(accept.error) ?? 'Det lykkedes ikke. Prøv igen.'}
            </p>
          )}
          <div className="flex justify-end gap-2">
            <button
              type="button"
              onClick={() => setOpen(false)}
              className="px-3 py-2 text-sm font-medium border border-gray-300 rounded-lg hover:bg-gray-50 transition-colors"
            >
              Annuller
            </button>
            <button
              type="submit"
              disabled={!legalName.trim() || !isCvr(cvr) || accept.isPending}
              data-testid="dpa-accept"
              className="px-3 py-2 text-sm font-semibold bg-brand-700 text-white rounded-lg hover:bg-brand-800 disabled:opacity-50 disabled:cursor-not-allowed transition-colors"
            >
              {accept.isPending ? 'Accepterer…' : 'Acceptér'}
            </button>
          </div>
        </form>
      </Modal>
    </div>
  )
}
