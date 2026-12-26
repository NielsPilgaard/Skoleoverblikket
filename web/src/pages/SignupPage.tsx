import { useState, useEffect, useRef } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Helmet } from 'react-helmet-async'
import keycloak, { seedPostSignupToken } from '../auth/keycloak'
import { BILLING_INTERVAL_STORAGE_KEY, parseBillingInterval } from '../lib/billingInterval'
import { problemDetail } from '../lib/problem'
import { readPartnerLink } from '../lib/partner'
import { schoolNameFrom } from '../lib/schoolName'
import { getApiV1TenantsTrialOptions } from '../api/generated/@tanstack/react-query.gen'
import { postApiV1Tenants } from '../api/generated/sdk.gen'
import AgreementLinks from '../components/AgreementLinks'
import CompanySearch, { isLegalParty, type LegalParty } from '../components/CompanySearch'

const SELF_SERVE_ENABLED = true
const TRIAL_DAYS = 30

interface ValidationErrors {
  name?: string
  adminEmail?: string
  adminFirstName?: string
  adminLastName?: string
  adminPassword?: string
  legalName?: string
  cvr?: string
  acceptDataProcessingAgreement?: string
  general?: string
}

export default function SignupPage() {
  const [adminFirstName, setAdminFirstName] = useState('')
  const [adminLastName, setAdminLastName] = useState('')
  const [adminEmail, setAdminEmail] = useState('')
  const [adminPassword, setAdminPassword] = useState('')
  const [showPassword, setShowPassword] = useState(false)
  const [legalParty, setLegalParty] = useState<LegalParty>({ name: '', cvr: '' })
  // Undefined until the admin types, so it follows the school they pick.
  const [typedName, setTypedName] = useState<string>()
  const name = typedName ?? schoolNameFrom(legalParty.name)
  const [acceptDpa, setAcceptDpa] = useState(false)
  const [pending, setPending] = useState(false)
  const [errors, setErrors] = useState<ValidationErrors>({})
  const redirectingRef = useRef(false)

  // A partner's link (?ref=KODE&dage=60) can give a longer trial. The API decides; it ignores unknown codes.
  const { referralCode, referralTrialDays } = readPartnerLink(window.location.search)
  const { data: trial } = useQuery({
    ...getApiV1TenantsTrialOptions({ query: { ref: referralCode ?? '', days: referralTrialDays } }),
    enabled: !!referralCode,
  })
  // While loading or if the lookup fails, don't promise a number that may be wrong.
  const trialDays = referralCode ? trial?.days : TRIAL_DAYS

  // If already logged in, go straight to setup
  useEffect(() => {
    if (keycloak.authenticated) {
      window.location.replace('/setup')
    }
  }, [])

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault()
    setErrors({})
    setPending(true)

    try {
      const { data, error, response } = await postApiV1Tenants({
        body: {
          name,
          adminEmail,
          adminFirstName,
          adminLastName,
          adminPassword,
          legalName: legalParty.name,
          cvr: legalParty.cvr,
          acceptDataProcessingAgreement: acceptDpa,
          referralCode,
          referralTrialDays,
        },
      })

      if (data) {
        redirectingRef.current = true
        seedPostSignupToken(data.accessToken, data.refreshToken ?? '')
        const interval = parseBillingInterval(
          new URLSearchParams(window.location.search).get('interval')
        )
        if (interval) {
          localStorage.setItem(BILLING_INTERVAL_STORAGE_KEY, interval)
        }
        window.location.href = `/setup?schoolName=${encodeURIComponent(name)}`
        return
      }

      if (response?.status === 400) {
        const fieldErrors: ValidationErrors = {}
        const validation = (error ?? {}) as { errors?: Record<string, string[]> }
        for (const [field, msgs] of Object.entries(validation.errors ?? {})) {
          const key = (field.charAt(0).toLowerCase() + field.slice(1)) as keyof ValidationErrors
          fieldErrors[key] = msgs[0]
        }
        setErrors(fieldErrors)
      } else if (response?.status === 409) {
        setErrors({
          adminEmail:
            problemDetail(error) ??
            'Der findes allerede en bruger med den e-mail. En bruger kan kun høre til én skole, så brug en anden e-mail til den nye skole.',
        })
      } else if (response?.status === 502) {
        setErrors({ general: 'Der opstod en fejl ved oprettelse af brugerkonto. Prøv igen.' })
      } else {
        setErrors({ general: 'Der opstod en fejl. Prøv igen.' })
      }
    } catch {
      setErrors({ general: 'Kunne ikke oprette forbindelse til serveren.' })
    } finally {
      if (!redirectingRef.current) {
        setPending(false)
      }
    }
  }

  if (!SELF_SERVE_ENABLED) {
    return (
      <div className="min-h-screen bg-brand-50 flex items-center justify-center p-4">
        <Helmet>
          <meta name="robots" content="noindex,nofollow" />
        </Helmet>
        <div className="bg-white rounded-2xl shadow-lg w-full max-w-md text-center px-8 py-12">
          <span className="font-display text-2xl font-semibold text-brand-800">
            Skoleoverblikket
          </span>
          <h1 className="mt-4 text-lg font-semibold text-gray-900">Kommer snart</h1>
          <p className="mt-2 text-sm text-gray-500">
            Tilmelding er ikke åben endnu. Følg med for opdateringer.
          </p>
          <p className="mt-6 text-xs text-gray-400">
            Har du allerede en konto?{' '}
            <a href="/login" className="text-brand-600 hover:underline">
              Log ind
            </a>
          </p>
        </div>
      </div>
    )
  }

  return (
    <div className="min-h-screen bg-brand-50 flex items-center justify-center p-4">
      <Helmet>
        <title>Opret din skole — Skoleoverblikket</title>
      </Helmet>
      <div className="bg-white rounded-2xl shadow-lg w-full max-w-md">
        {/* Header */}
        <div className="px-8 pt-8 pb-6 border-b border-gray-100 text-center">
          <span className="font-display text-2xl font-semibold text-brand-800">
            Skoleoverblikket
          </span>
          <h1 className="mt-3 text-lg font-semibold text-gray-900">Opret din skole</h1>
          <p className="mt-1 text-sm text-gray-500" data-testid="signup-trial">
            {trialDays ? `${trialDays} dages gratis prøveperiode` : 'Gratis prøveperiode'} · Intet
            kreditkort
          </p>
        </div>

        <form onSubmit={handleSubmit} className="px-8 py-6 space-y-5">
          <CompanySearch
            value={legalParty}
            onChange={setLegalParty}
            nameError={errors.legalName}
            cvrError={errors.cvr}
            autoFocus
          />

          {/* School name: filled in from the register, so it only shows once there is a school. */}
          {legalParty.name.trim() && (
            <div>
              <label
                htmlFor="signup-field-name"
                className="block text-sm font-medium text-gray-700 mb-1"
              >
                Skolens navn *
              </label>
              <input
                value={name}
                onChange={(e) => setTypedName(e.target.value)}
                placeholder="Vores Friskole"
                required
                id="signup-field-name"
                autoComplete="organization"
                aria-invalid={!!errors.name}
                aria-describedby={errors.name ? 'signup-field-name-error' : undefined}
                data-testid="signup-name"
                className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
              />
              {errors.name && (
                <p id="signup-field-name-error" className="mt-1 text-xs text-red-600">
                  {errors.name}
                </p>
              )}
            </div>
          )}

          {/* Admin name */}
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label
                htmlFor="signup-field-first-name"
                className="block text-sm font-medium text-gray-700 mb-1"
              >
                Fornavn *
              </label>
              <input
                value={adminFirstName}
                onChange={(e) => setAdminFirstName(e.target.value)}
                placeholder="Anne"
                required
                id="signup-field-first-name"
                autoComplete="given-name"
                aria-invalid={!!errors.adminFirstName}
                aria-describedby={
                  errors.adminFirstName ? 'signup-field-first-name-error' : undefined
                }
                data-testid="signup-first-name"
                className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
              />
              {errors.adminFirstName && (
                <p id="signup-field-first-name-error" className="mt-1 text-xs text-red-600">
                  {errors.adminFirstName}
                </p>
              )}
            </div>
            <div>
              <label
                htmlFor="signup-field-last-name"
                className="block text-sm font-medium text-gray-700 mb-1"
              >
                Efternavn *
              </label>
              <input
                value={adminLastName}
                onChange={(e) => setAdminLastName(e.target.value)}
                placeholder="Jensen"
                required
                id="signup-field-last-name"
                autoComplete="family-name"
                aria-invalid={!!errors.adminLastName}
                aria-describedby={errors.adminLastName ? 'signup-field-last-name-error' : undefined}
                data-testid="signup-last-name"
                className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
              />
              {errors.adminLastName && (
                <p id="signup-field-last-name-error" className="mt-1 text-xs text-red-600">
                  {errors.adminLastName}
                </p>
              )}
            </div>
          </div>

          {/* Email */}
          <div>
            <label
              htmlFor="signup-field-email"
              className="block text-sm font-medium text-gray-700 mb-1"
            >
              E-mail *
            </label>
            <input
              type="email"
              value={adminEmail}
              onChange={(e) => setAdminEmail(e.target.value)}
              placeholder="anne@vores-friskole.dk"
              required
              id="signup-field-email"
              autoComplete="email"
              aria-invalid={!!errors.adminEmail}
              aria-describedby={errors.adminEmail ? 'signup-field-email-error' : undefined}
              data-testid="signup-email"
              className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
            />
            {errors.adminEmail && (
              <p
                id="signup-field-email-error"
                className="mt-1 text-xs text-red-600"
                data-testid="signup-email-error"
              >
                {errors.adminEmail}
              </p>
            )}
          </div>

          {/* Password */}
          <div>
            <label
              htmlFor="signup-field-password"
              className="block text-sm font-medium text-gray-700 mb-1"
            >
              Adgangskode *
            </label>
            <div className="relative">
              <input
                type={showPassword ? 'text' : 'password'}
                value={adminPassword}
                onChange={(e) => setAdminPassword(e.target.value)}
                placeholder="Mindst 8 tegn"
                required
                minLength={8}
                maxLength={128}
                id="signup-field-password"
                autoComplete="new-password"
                aria-invalid={!!errors.adminPassword}
                aria-describedby={errors.adminPassword ? 'signup-field-password-error' : undefined}
                data-testid="signup-password"
                className="w-full px-3 py-2 pr-10 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
              />
              <button
                type="button"
                onClick={() => setShowPassword((v) => !v)}
                className="absolute right-2.5 top-1/2 -translate-y-1/2 text-gray-400 hover:text-gray-600"
                aria-label={showPassword ? 'Skjul adgangskode' : 'Vis adgangskode'}
              >
                {showPassword ? (
                  <svg
                    width="16"
                    height="16"
                    viewBox="0 0 24 24"
                    fill="none"
                    stroke="currentColor"
                    strokeWidth="2"
                  >
                    <path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94" />
                    <path d="M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19" />
                    <line x1="1" y1="1" x2="23" y2="23" />
                  </svg>
                ) : (
                  <svg
                    width="16"
                    height="16"
                    viewBox="0 0 24 24"
                    fill="none"
                    stroke="currentColor"
                    strokeWidth="2"
                  >
                    <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z" />
                    <circle cx="12" cy="12" r="3" />
                  </svg>
                )}
              </button>
            </div>
            {errors.adminPassword && (
              <p id="signup-field-password-error" className="mt-1 text-xs text-red-600">
                {errors.adminPassword}
              </p>
            )}
          </div>

          <div>
            <label className="flex items-start gap-2.5 text-sm text-gray-700 cursor-pointer">
              <input
                type="checkbox"
                checked={acceptDpa}
                onChange={(e) => setAcceptDpa(e.target.checked)}
                data-testid="signup-accept-dpa"
                className="mt-0.5 h-4 w-4 rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500"
              />
              <span>
                Jeg accepterer <AgreementLinks /> på vegne af skolen.
              </span>
            </label>
            {errors.acceptDataProcessingAgreement && (
              <p className="mt-1 text-xs text-red-600">{errors.acceptDataProcessingAgreement}</p>
            )}
          </div>

          {errors.general && (
            <p className="text-sm text-red-600 bg-red-50 px-3 py-2 rounded-lg">{errors.general}</p>
          )}

          <button
            type="submit"
            disabled={
              !name.trim() ||
              !adminEmail.trim() ||
              !adminFirstName.trim() ||
              !adminLastName.trim() ||
              !adminPassword ||
              !isLegalParty(legalParty) ||
              !acceptDpa ||
              pending
            }
            className="w-full py-2.5 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 disabled:opacity-50 disabled:cursor-not-allowed transition-colors"
            data-testid="signup-submit"
          >
            {pending ? 'Opretter skole…' : 'Opret skole'}
          </button>
        </form>

        <div className="px-8 pb-6 text-center">
          <p className="text-xs text-gray-400">
            Har du allerede en konto?{' '}
            <a href="/login" className="text-brand-600 hover:underline">
              Log ind
            </a>
          </p>
        </div>
      </div>
    </div>
  )
}
