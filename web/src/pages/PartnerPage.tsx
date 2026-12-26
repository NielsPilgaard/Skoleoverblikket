import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { QRCodeSVG } from 'qrcode.react'
import { Helmet } from 'react-helmet-async'
import { getApiV1PartnerSchoolsOptions } from '../api/generated/@tanstack/react-query.gen'
import { useAuth } from '../auth/useAuth'
import Logo from '../components/Logo'
import PartnerOverview from '../components/PartnerOverview'
import { partnerSignupLink } from '../lib/partner'

/** A sales partner's only page: the QR code to show a school, and the schools they landed. */
export default function PartnerPage() {
  const { logout } = useAuth()
  const { data, isError } = useQuery(getApiV1PartnerSchoolsOptions())

  return (
    <div className="min-h-dvh bg-brand-50">
      <Helmet>
        <title>Mine skoler — Skoleoverblikket</title>
      </Helmet>
      <header className="bg-white border-b border-gray-200">
        <div className="max-w-xl mx-auto px-4 py-2 flex items-center gap-2.5">
          <Logo variant="light" size={24} />
          <span className="flex-1 font-display text-lg font-semibold text-brand-800">
            Skoleoverblikket
          </span>
          <button
            type="button"
            onClick={logout}
            className="min-h-11 px-2 text-sm text-gray-600 hover:text-gray-900"
          >
            Log ud
          </button>
        </div>
      </header>

      <main className="max-w-xl mx-auto px-4 py-6 space-y-6">
        <h1 className="font-display text-2xl font-semibold text-gray-900">Mine skoler</h1>
        {isError ? (
          <p className="text-sm text-red-700">Kunne ikke hente dine skoler. Genindlæs siden.</p>
        ) : !data ? (
          <p className="text-sm text-gray-600">Henter…</p>
        ) : (
          <>
            <InviteCard code={data.code} trialDays={data.trialDays} />
            <div className="bg-white border border-gray-200 rounded-2xl p-5">
              <PartnerOverview overview={data} />
            </div>
          </>
        )}
      </main>
    </div>
  )
}

function InviteCard({ code, trialDays }: { code: string; trialDays: number }) {
  const link = partnerSignupLink(code)
  const [message, setMessage] = useState('')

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
    <div className="bg-white border border-gray-200 rounded-2xl p-5 text-center space-y-4">
      <p className="text-sm text-gray-700">
        Lad skolen scanne koden. Så kan den prøve alt gratis i {trialDays} dage.
      </p>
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
  )
}
