import { useQuery } from '@tanstack/react-query'
import { Helmet } from 'react-helmet-async'
import { Link } from 'react-router-dom'
import { getApiV1PartnerSchoolsOptions } from '../api/generated/@tanstack/react-query.gen'
import { trialChoices } from '../lib/partner'

/**
 * Where a sales partner lands. The phone is often out in front of a school, so no commission and no other
 * schools here: they are one tap away on Mine skoler.
 */
export default function PartnerInvitePage() {
  const { data, isError } = useQuery(getApiV1PartnerSchoolsOptions())

  return (
    <>
      <Helmet>
        <title>Invitér en skole — Skoleoverblikket</title>
      </Helmet>
      <h1 className="font-display text-2xl font-semibold text-gray-900">Invitér en skole</h1>
      <section className="bg-white border border-gray-200 rounded-2xl p-5 space-y-4">
        <h2 className="text-base font-semibold text-gray-900">
          Hvor længe skal skolen prøve gratis?
        </h2>
        {isError ? (
          <p className="text-sm text-red-700">Kunne ikke hente dit link. Genindlæs siden.</p>
        ) : !data ? (
          <p className="text-sm text-gray-600">Henter…</p>
        ) : (
          <div className="grid grid-cols-2 gap-3">
            {trialChoices(data.maxTrialDays).map((days) => (
              <Link
                key={days}
                to={`/partner/inviter/${days}`}
                data-testid={`partner-trial-${days}`}
                className="min-h-14 flex items-center justify-center rounded-lg border border-brand-300 bg-brand-50 text-base font-medium text-brand-800 hover:bg-brand-100 transition-colors"
              >
                {days} dage
              </Link>
            ))}
          </div>
        )}
      </section>
      <Link
        to="/partner/skoler"
        data-testid="partner-schools-link"
        className="min-h-14 flex items-center justify-between px-5 bg-white border border-gray-200 rounded-2xl text-base font-medium text-gray-900 hover:bg-gray-50 transition-colors"
      >
        Mine skoler
        <span aria-hidden="true">›</span>
      </Link>
    </>
  )
}
