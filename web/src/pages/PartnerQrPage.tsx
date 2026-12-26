import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { QRCodeSVG } from 'qrcode.react'
import { Helmet } from 'react-helmet-async'
import { Link, Navigate, useParams } from 'react-router-dom'
import { getApiV1PartnerSchoolsOptions } from '../api/generated/@tanstack/react-query.gen'
import { partnerSignupLink, trialChoices } from '../lib/partner'

/** The page a partner shows a school. Only what the school may see: no commission, schools or other lengths. */
export default function PartnerQrPage() {
  const trialDays = Number(useParams().days)
  const { data, isError } = useQuery(getApiV1PartnerSchoolsOptions())
  const [message, setMessage] = useState('')

  if (isError) {
    return <p className="text-sm text-red-700">Kunne ikke hente dit link. Genindlæs siden.</p>
  }
  if (!data) return <p className="text-sm text-gray-600">Henter…</p>
  if (!trialChoices(data.maxTrialDays).includes(trialDays))
    return <Navigate to="/partner" replace />

  const link = partnerSignupLink(data.code, trialDays)

  async function share() {
    setMessage('')
    try {
      if (navigator.share) {
        await navigator.share({ title: 'Prøv Skoleoverblikket', url: link })
        return
      }
      await navigator.clipboard.writeText(link)
      setMessage('Linket er kopieret.')
    } catch (err) {
      // Closing the phone's share menu is not an error.
      if ((err as Error).name !== 'AbortError') setMessage('Kopiér linket herover.')
    }
  }

  return (
    <>
      <Helmet>
        <title>Prøv Skoleoverblikket — Skoleoverblikket</title>
      </Helmet>
      <Link
        to="/partner"
        className="min-h-11 inline-flex items-center text-sm text-gray-600 hover:text-gray-900"
      >
        ‹ Tilbage
      </Link>
      <div className="bg-white border border-gray-200 rounded-2xl p-5 text-center space-y-4">
        <h1 className="font-display text-xl font-semibold text-gray-900">
          Prøv alt gratis i {trialDays} dage
        </h1>
        <p className="text-sm text-gray-700">Scan koden med telefonens kamera.</p>
        <QRCodeSVG
          value={link}
          size={240}
          marginSize={2}
          title="QR-kode til at oprette en skole"
          className="mx-auto w-full max-w-60 h-auto"
          data-testid="partner-qr"
        />
        <p className="text-sm text-gray-600 break-all select-all" data-testid="partner-link">
          {link}
        </p>
        <button
          type="button"
          onClick={share}
          data-testid="partner-share"
          className="w-full min-h-11 px-4 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors"
        >
          Del link
        </button>
        <p role="status" className="text-sm text-gray-700 empty:hidden">
          {message}
        </p>
      </div>
    </>
  )
}
