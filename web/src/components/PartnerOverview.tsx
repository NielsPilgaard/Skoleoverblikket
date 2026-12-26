import type { PartnerOverviewDto, PartnerSchoolStatus } from '../api/generated/types.gen'
import { formatDate, formatMonth, formatOere, partnerSchoolStatusLabel } from '../lib/partner'

const statusColors: Record<PartnerSchoolStatus, string> = {
  Trial: 'bg-blue-100 text-blue-700',
  Paying: 'bg-green-100 text-green-700',
  Stopped: 'bg-gray-100 text-gray-700',
}

/** A partner's schools and commission. The same on the partner's own page and in the backoffice. */
export default function PartnerOverview({ overview }: { overview: PartnerOverviewDto }) {
  const { schools = [], commissionMonths = [] } = overview
  return (
    <div className="space-y-6">
      <section>
        <h2 className="text-base font-semibold text-gray-900">
          Skoler <span className="font-normal text-gray-500">({schools.length})</span>
        </h2>
        {schools.length === 0 ? (
          <p className="mt-2 text-sm text-gray-600">
            Ingen skoler endnu. En skole kommer på listen, når den opretter sig med linket.
          </p>
        ) : (
          <ul className="mt-2 divide-y divide-gray-100" data-testid="partner-schools">
            {schools.map((school) => (
              <li
                key={`${school.name}-${school.signedUpAt}`}
                className="py-3 flex items-start justify-between gap-3"
              >
                <div className="min-w-0">
                  <p className="text-sm font-medium text-gray-900 break-words">{school.name}</p>
                  <p className="text-sm text-gray-600">Oprettet {formatDate(school.signedUpAt)}</p>
                  {school.trialEnd && (
                    <p className="text-sm text-gray-600">
                      Prøveperiode til {formatDate(school.trialEnd)}
                    </p>
                  )}
                </div>
                <span
                  className={`shrink-0 px-2 py-0.5 rounded-full text-xs font-medium ${statusColors[school.status]}`}
                >
                  {partnerSchoolStatusLabel[school.status]}
                </span>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section>
        <h2 className="text-base font-semibold text-gray-900">Provision</h2>
        <dl className="mt-2 text-sm">
          <div className="flex justify-between gap-3 py-2 font-semibold text-gray-900">
            <dt>I alt</dt>
            <dd data-testid="partner-commission-total">{formatOere(overview.commissionTotal)}</dd>
          </div>
          {commissionMonths.map((m) => (
            <div
              key={m.month}
              className="flex justify-between gap-3 py-2 border-t border-gray-100 text-gray-700"
            >
              <dt className="first-letter:uppercase">{formatMonth(m.month)}</dt>
              <dd>{formatOere(m.amount)}</dd>
            </div>
          ))}
        </dl>
        {commissionMonths.length === 0 && (
          <p className="text-sm text-gray-600">Provisionen kommer her, når en skole betaler.</p>
        )}
      </section>
    </div>
  )
}
