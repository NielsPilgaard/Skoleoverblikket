import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  getApiV1AdminPartnersOptions,
  getApiV1AdminPartnersQueryKey,
  getApiV1AdminTenantsBySchoolIdPartnerOptions,
  getApiV1AdminTenantsBySchoolIdPartnerQueryKey,
  putApiV1AdminTenantsBySchoolIdPartnerMutation,
} from '../../api/generated/@tanstack/react-query.gen'
import { problemDetail } from '../../lib/problem'

/** Which sales partner gets commission on the school. Set by hand when it signed up without the link. */
export default function SchoolPartnerCard({ schoolId }: { schoolId: string }) {
  const qc = useQueryClient()
  const path = { schoolId }
  const currentQuery = useQuery(getApiV1AdminTenantsBySchoolIdPartnerOptions({ path }))
  const partnersQuery = useQuery(getApiV1AdminPartnersOptions())
  const current = currentQuery.data
  const partners = partnersQuery.data
  const save = useMutation({
    ...putApiV1AdminTenantsBySchoolIdPartnerMutation(),
    onSuccess: async () => {
      await Promise.all([
        qc.invalidateQueries({ queryKey: getApiV1AdminTenantsBySchoolIdPartnerQueryKey({ path }) }),
        qc.invalidateQueries({ queryKey: getApiV1AdminPartnersQueryKey() }),
      ])
    },
  })

  if (!current || !partners) {
    if (!currentQuery.isError && !partnersQuery.isError) return null
    return (
      <div className="bg-white border border-gray-200 rounded-xl p-5">
        <h2 className="text-base font-semibold text-gray-900">Partner</h2>
        <p className="mt-1 text-sm text-red-700">Kunne ikke hente partneren.</p>
        <button
          type="button"
          onClick={() => {
            if (currentQuery.isError) currentQuery.refetch()
            if (partnersQuery.isError) partnersQuery.refetch()
          }}
          className="mt-3 text-sm px-3 py-2 rounded-lg font-medium bg-indigo-50 text-indigo-700 hover:bg-indigo-100"
        >
          Prøv igen
        </button>
      </div>
    )
  }
  const currentId = current.partner?.partnerId ?? ''

  function submit(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const partnerId = String(new FormData(e.currentTarget).get('partnerId'))
    save.mutate({ path, body: { partnerId: partnerId || null } })
  }

  return (
    <div
      data-testid="school-partner-card"
      className="bg-white border border-gray-200 rounded-xl p-5"
    >
      <h2 className="text-base font-semibold text-gray-900">Partner</h2>
      <p className="mt-1 text-sm text-gray-600">
        Får provision af det, skolen betaler fra nu af. Prøveperioden ændres ikke, og provision, der
        allerede er optjent, bliver hos den tidligere partner.
      </p>
      <form key={currentId} onSubmit={submit} className="mt-3 flex flex-wrap items-center gap-3">
        <select
          name="partnerId"
          defaultValue={currentId}
          aria-label="Partner"
          data-testid="school-partner"
          className="px-3 py-2 border border-gray-300 rounded-lg text-sm bg-white"
        >
          <option value="">Ingen partner</option>
          {partners
            .filter((p) => p.isActive || p.id === currentId)
            .map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
        </select>
        <button
          type="submit"
          disabled={save.isPending}
          data-testid="school-partner-save"
          className="text-sm px-3 py-2 rounded-lg font-medium bg-indigo-50 text-indigo-700 hover:bg-indigo-100 disabled:opacity-50"
        >
          Gem
        </button>
        {save.isSuccess && (
          <span role="status" className="text-sm text-green-700">
            Gemt
          </span>
        )}
      </form>
      {save.isError && (
        <p className="mt-2 text-sm text-red-700">
          {problemDetail(save.error) ?? 'Det lykkedes ikke.'}
        </p>
      )}
    </div>
  )
}
