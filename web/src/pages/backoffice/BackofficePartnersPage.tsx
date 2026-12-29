import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getApiV1AdminPartnersByIdOverviewOptions,
  getApiV1AdminPartnersOptions,
  getApiV1AdminPartnersQueryKey,
  postApiV1AdminPartnersByIdInvitationMutation,
  postApiV1AdminPartnersMutation,
  putApiV1AdminPartnersByIdMutation,
} from '../../api/generated/@tanstack/react-query.gen'
import type { PartnerDto, PartnerLoginState } from '../../api/generated/types.gen'
import PartnerOverview from '../../components/PartnerOverview'
import { formatOere, partnerSignupLink } from '../../lib/partner'
import { problemDetail } from '../../lib/problem'

const loginLabel: Record<PartnerLoginState, string> = {
  NotInvited: 'Ikke inviteret',
  Invited: 'Inviteret, mangler adgangskode',
  HasLogin: 'Har login',
}

const inputClass = 'mt-1 block w-full px-3 py-2 border border-gray-300 rounded-lg text-sm'
const primaryButton =
  'px-3 py-2 text-sm font-medium bg-indigo-600 text-white rounded-lg hover:bg-indigo-700 disabled:opacity-50'
const secondaryButton =
  'px-3 py-2 text-sm font-medium bg-indigo-50 text-indigo-700 rounded-lg hover:bg-indigo-100 disabled:opacity-50'

/** Sales partners: their link, terms, login and what we owe them. */
export default function BackofficePartnersPage() {
  const { data: partners, isError } = useQuery(getApiV1AdminPartnersOptions())
  const [creating, setCreating] = useState(false)

  return (
    <div className="max-w-3xl space-y-4">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-semibold text-gray-900">Partnere</h1>
        {!creating && (
          <button
            type="button"
            onClick={() => setCreating(true)}
            data-testid="partner-new"
            className={primaryButton}
          >
            Ny partner
          </button>
        )}
      </div>
      {creating && <CreatePartner onDone={() => setCreating(false)} />}
      {isError && <p className="text-sm text-red-700">Kunne ikke hente partnere.</p>}
      {partners?.length === 0 && !creating && (
        <p className="text-sm text-gray-600">Ingen partnere endnu.</p>
      )}
      {partners?.map((p) => (
        <PartnerCard key={p.id} partner={p} />
      ))}
    </div>
  )
}

interface Terms {
  name: string
  email: string
  maxTrialDays: number
  commissionPercent: number
  commissionMonths: number
}

/** The fields shared by create and edit. */
function readTerms(form: FormData): Terms {
  return {
    name: String(form.get('name')),
    email: String(form.get('email')),
    maxTrialDays: Number(form.get('maxTrialDays')),
    commissionPercent: Number(form.get('commissionPercent')),
    commissionMonths: Number(form.get('commissionMonths')),
  }
}

function TermsFields({ defaults, emailLocked }: { defaults?: Terms; emailLocked?: boolean }) {
  return (
    <>
      <label className="block text-sm font-medium text-gray-700">
        Navn
        <input
          name="name"
          defaultValue={defaults?.name}
          required
          maxLength={200}
          data-testid="partner-name"
          className={inputClass}
        />
      </label>
      <label className="block text-sm font-medium text-gray-700">
        E-mail
        <input
          name="email"
          type="email"
          defaultValue={defaults?.email}
          required
          readOnly={emailLocked}
          data-testid="partner-email"
          className={`${inputClass} read-only:bg-gray-50 read-only:text-gray-600`}
        />
        {emailLocked && (
          <span className="font-normal text-gray-600">Partneren logger ind med den.</span>
        )}
      </label>
      <label className="block text-sm font-medium text-gray-700">
        Længste prøveperiode (dage)
        <input
          name="maxTrialDays"
          type="number"
          min={30}
          max={365}
          defaultValue={defaults?.maxTrialDays ?? 180}
          required
          className={inputClass}
        />
        <span className="font-normal text-gray-600">Partneren vælger længden for hver skole.</span>
      </label>
      <label className="block text-sm font-medium text-gray-700">
        Provision (%, uden moms)
        <input
          name="commissionPercent"
          type="number"
          min={0}
          max={100}
          step="0.01"
          defaultValue={defaults?.commissionPercent}
          required
          data-testid="partner-percent"
          className={inputClass}
        />
      </label>
      <label className="block text-sm font-medium text-gray-700">
        Måneder med provision
        <input
          name="commissionMonths"
          type="number"
          min={0}
          max={120}
          defaultValue={defaults?.commissionMonths ?? 24}
          required
          className={inputClass}
        />
      </label>
    </>
  )
}

function CreatePartner({ onDone }: { onDone: () => void }) {
  const qc = useQueryClient()
  const create = useMutation({
    ...postApiV1AdminPartnersMutation(),
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: getApiV1AdminPartnersQueryKey() })
      onDone()
    },
  })

  function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    create.mutate({ body: { ...readTerms(form), code: String(form.get('code')) } })
  }

  return (
    <form
      onSubmit={submit}
      className="bg-white border border-gray-200 rounded-xl p-5 grid sm:grid-cols-2 gap-4"
    >
      <TermsFields />
      <label className="block text-sm font-medium text-gray-700">
        Referral-link
        <input
          name="code"
          required
          pattern="[A-Za-z0-9\-]{3,20}"
          title="3-20 tegn: bogstaver (A-Z), tal og bindestreg"
          autoComplete="off"
          data-testid="partner-code"
          className={`${inputClass} uppercase`}
        />
        <span className="font-normal text-gray-600">
          Skriv fx partnerens fornavn. Det står til sidst i linket og kan ikke ændres senere.
        </span>
      </label>
      <div className="sm:col-span-2 flex gap-2">
        <button
          type="submit"
          disabled={create.isPending}
          data-testid="partner-create"
          className={primaryButton}
        >
          Opret partner
        </button>
        <button type="button" onClick={onDone} className={secondaryButton}>
          Annuller
        </button>
      </div>
      {create.isError && (
        <p className="sm:col-span-2 text-sm text-red-700">
          {problemDetail(create.error) ?? 'Det lykkedes ikke. Tjek felterne.'}
        </p>
      )}
    </form>
  )
}

function PartnerCard({ partner }: { partner: PartnerDto }) {
  const qc = useQueryClient()
  const [open, setOpen] = useState<'edit' | 'overview' | null>(null)
  const refresh = () => qc.invalidateQueries({ queryKey: getApiV1AdminPartnersQueryKey() })
  const save = useMutation({
    ...putApiV1AdminPartnersByIdMutation(),
    onSuccess: async () => {
      invite.reset()
      await refresh()
      setOpen(null)
    },
  })
  const invite = useMutation({
    ...postApiV1AdminPartnersByIdInvitationMutation(),
    onSuccess: () => save.reset(),
    // Also after a failed email: the login exists by then.
    onSettled: refresh,
  })
  const path = { id: partner.id }
  const error = save.error ?? invite.error

  function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    save.mutate({ path, body: { ...readTerms(form), isActive: form.get('isActive') === 'on' } })
  }

  return (
    <section
      data-testid="partner-card"
      className="bg-white border border-gray-200 rounded-xl p-5 space-y-4"
    >
      <div>
        <h2 className="text-base font-semibold text-gray-900">
          {partner.name}
          {!partner.isActive && (
            <span className="ml-2 px-2 py-0.5 rounded-full text-xs font-medium bg-gray-100 text-gray-700">
              Inaktiv
            </span>
          )}
        </h2>
        <p className="text-sm text-gray-600">
          {partner.email} · {loginLabel[partner.login]}
        </p>
        <p className="text-sm text-gray-600">
          Referral-link:{' '}
          <span className="break-all select-all">{partnerSignupLink(partner.code)}</span>
        </p>
      </div>

      <dl className="grid grid-cols-2 gap-4 text-sm">
        <div>
          <dt className="text-gray-600">Skoler</dt>
          <dd className="font-medium text-gray-900">{partner.schoolCount}</dd>
        </div>
        <div>
          <dt className="text-gray-600">Provision i alt</dt>
          <dd className="font-medium text-gray-900">{formatOere(partner.commissionTotal)}</dd>
        </div>
      </dl>

      <div className="flex flex-wrap gap-2">
        <button
          type="button"
          onClick={() => setOpen(open === 'overview' ? null : 'overview')}
          aria-expanded={open === 'overview'}
          className={secondaryButton}
        >
          Skoler og provision
        </button>
        <button
          type="button"
          onClick={() => setOpen(open === 'edit' ? null : 'edit')}
          aria-expanded={open === 'edit'}
          className={secondaryButton}
        >
          Rediger
        </button>
        {partner.login !== 'HasLogin' && partner.isActive && (
          <button
            type="button"
            disabled={invite.isPending}
            onClick={() => invite.mutate({ path })}
            data-testid="partner-invite"
            className={secondaryButton}
          >
            {partner.login === 'Invited' ? 'Send invitation igen' : 'Send invitation'}
          </button>
        )}
      </div>
      {invite.isSuccess && (
        <p role="status" className="text-sm text-green-700">
          Invitationen er sendt til {partner.email}.
        </p>
      )}

      {open === 'overview' && <OverviewPanel partnerId={partner.id} />}
      {open === 'edit' && (
        <form onSubmit={submit} className="grid sm:grid-cols-2 gap-4">
          <TermsFields defaults={partner} emailLocked={partner.login !== 'NotInvited'} />
          <label className="flex items-start gap-2 text-sm text-gray-700 sm:col-span-2">
            <input
              type="checkbox"
              name="isActive"
              defaultChecked={partner.isActive}
              data-testid="partner-active"
              className="mt-0.5"
            />
            Aktiv. En inaktiv partner kan ikke logge ind eller få nye skoler, men får stadig
            provision af sine nuværende.
          </label>
          <p className="text-sm text-gray-600 sm:col-span-2">
            Nye vilkår gælder kun skoler, der kommer til fra nu af.
          </p>
          <div className="sm:col-span-2">
            <button type="submit" disabled={save.isPending} className={primaryButton}>
              Gem
            </button>
          </div>
        </form>
      )}
      {error && (
        <p className="text-sm text-red-700">
          {problemDetail(error) ?? 'Det lykkedes ikke. Prøv igen.'}
        </p>
      )}
    </section>
  )
}

function OverviewPanel({ partnerId }: { partnerId: string }) {
  const { data, isError } = useQuery(
    getApiV1AdminPartnersByIdOverviewOptions({ path: { id: partnerId } })
  )
  if (isError) return <p className="text-sm text-red-700">Kunne ikke hente provisionen.</p>
  if (!data) return <p className="text-sm text-gray-600">Henter…</p>
  return <PartnerOverview overview={data} />
}
