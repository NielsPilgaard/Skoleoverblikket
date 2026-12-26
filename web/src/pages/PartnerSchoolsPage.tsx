import { useQuery } from '@tanstack/react-query'
import { Helmet } from 'react-helmet-async'
import { Link } from 'react-router-dom'
import { getApiV1PartnerSchoolsOptions } from '../api/generated/@tanstack/react-query.gen'
import PartnerOverview from '../components/PartnerOverview'

/** A partner's schools and commission. Kept away from the QR code, so a school doesn't see it. */
export default function PartnerSchoolsPage() {
  const { data, isError } = useQuery(getApiV1PartnerSchoolsOptions())

  return (
    <>
      <Helmet>
        <title>Mine skoler — Skoleoverblikket</title>
      </Helmet>
      <Link
        to="/partner"
        className="min-h-11 inline-flex items-center text-sm text-gray-600 hover:text-gray-900"
      >
        ‹ Invitér en skole
      </Link>
      <h1 className="font-display text-2xl font-semibold text-gray-900">Mine skoler</h1>
      {isError ? (
        <p className="text-sm text-red-700">Kunne ikke hente dine skoler. Genindlæs siden.</p>
      ) : !data ? (
        <p className="text-sm text-gray-600">Henter…</p>
      ) : (
        <div className="bg-white border border-gray-200 rounded-2xl p-5">
          <PartnerOverview overview={data} />
        </div>
      )}
    </>
  )
}
