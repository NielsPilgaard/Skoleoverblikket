import { useEffect, useState } from 'react'
import { useParams } from 'react-router-dom'
import { Helmet } from 'react-helmet-async'
import keycloak, { logout, seedPostSignupToken } from '../auth/keycloak'
import Logo from '../components/Logo'
import {
  getApiV1PartnerInvitationsPreview,
  postApiV1PartnerInvitationsPassword,
} from '../api/generated/sdk.gen'
import type { PartnerInvitationPreview } from '../api/generated/types.gen'
import { problemDetail } from '../lib/problem'

const MIN_PASSWORD_LENGTH = 8

/** A new sales partner chooses their password and lands on Mine skoler, logged in. */
export default function PartnerInvitationPage() {
  const { token = '' } = useParams<{ token: string }>()
  const [preview, setPreview] = useState<PartnerInvitationPreview | null>(null)
  const [linkError, setLinkError] = useState('')
  const [password, setPassword] = useState('')
  const [showPassword, setShowPassword] = useState(false)
  const [passwordError, setPasswordError] = useState('')
  const [hasPassword, setHasPassword] = useState(false)
  const [saving, setSaving] = useState(false)

  useEffect(() => {
    // Someone else, such as the superadmin, may be logged in on this device.
    if (keycloak.authenticated) {
      logout({ redirectUri: window.location.href })
      return
    }
    getApiV1PartnerInvitationsPreview({ query: { token } })
      .then((res) => {
        if (res.data) setPreview(res.data)
        else if (res.response?.status === 404)
          setLinkError('Linket er ugyldigt eller udløbet. Bed os om at sende en ny invitation.')
        else setLinkError('Vi kan ikke hente invitationen lige nu. Genindlæs siden om lidt.')
      })
      .catch(() => setLinkError('Vi kan ikke hente invitationen lige nu. Genindlæs siden om lidt.'))
  }, [token])

  async function submit(e: React.FormEvent) {
    e.preventDefault()
    setSaving(true)
    setPasswordError('')
    try {
      const res = await postApiV1PartnerInvitationsPassword({ body: { token, password } })
      if (res.data) {
        seedPostSignupToken(res.data.accessToken, res.data.refreshToken ?? '')
        window.location.assign('/partner')
        return
      }
      if (res.response?.status === 409) setHasPassword(true)
      else setPasswordError(problemDetail(res.error) ?? 'Der opstod en fejl. Prøv igen.')
    } catch {
      setPasswordError('Der opstod en fejl. Prøv igen.')
    }
    setSaving(false)
  }

  return (
    <div className="min-h-dvh flex items-center justify-center bg-brand-50 px-4">
      <Helmet>
        <title>Partner — Skoleoverblikket</title>
        <meta name="robots" content="noindex,nofollow" />
      </Helmet>
      <div className="max-w-md w-full bg-white rounded-2xl shadow-lg p-8 space-y-5">
        <div className="flex justify-center">
          <Logo variant="light" size={40} />
        </div>
        {linkError ? (
          <p className="text-sm text-gray-700 text-center" data-testid="partner-invitation-error">
            {linkError}
          </p>
        ) : hasPassword ? (
          <div className="text-center space-y-4">
            <p className="text-sm text-gray-700">Du har allerede en adgangskode.</p>
            <a
              href="/login"
              className="inline-block px-5 py-2.5 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700"
            >
              Log ind
            </a>
          </div>
        ) : !preview ? (
          <p className="text-sm text-gray-600 text-center">Henter invitationen…</p>
        ) : (
          <form onSubmit={submit} className="space-y-4">
            <div className="text-center">
              <h1 className="text-lg font-semibold text-gray-900">Hej {preview.name}</h1>
              <p className="mt-1 text-sm text-gray-600">
                Vælg en adgangskode til dit partnerlogin. Du logger ind med {preview.email}.
              </p>
            </div>
            {/* Lets the browser's password manager save the password under the right email. */}
            <input
              type="email"
              name="username"
              autoComplete="username"
              value={preview.email}
              readOnly
              hidden
            />
            <div>
              <label htmlFor="new-password" className="block text-sm font-medium text-gray-700">
                Adgangskode
              </label>
              <div className="relative mt-1">
                <input
                  id="new-password"
                  type={showPassword ? 'text' : 'password'}
                  autoComplete="new-password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  maxLength={128}
                  data-testid="partner-password"
                  className="w-full px-3 py-2 pr-16 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500"
                />
                <button
                  type="button"
                  onClick={() => setShowPassword((v) => !v)}
                  className="absolute inset-y-0 right-0 px-3 text-sm text-gray-600 hover:text-gray-800"
                >
                  {showPassword ? 'Skjul' : 'Vis'}
                </button>
              </div>
              <p className="mt-1 text-xs text-gray-600">Mindst {MIN_PASSWORD_LENGTH} tegn.</p>
            </div>
            {passwordError && <p className="text-sm text-red-700">{passwordError}</p>}
            <button
              type="submit"
              disabled={saving || password.length < MIN_PASSWORD_LENGTH}
              data-testid="partner-password-submit"
              className="w-full min-h-11 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors disabled:opacity-50"
            >
              {saving ? 'Gemmer…' : 'Gem og fortsæt'}
            </button>
          </form>
        )}
      </div>
    </div>
  )
}
