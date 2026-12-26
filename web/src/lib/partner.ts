import type { PartnerSchoolStatus } from '../api/generated/types.gen'

export const partnerSchoolStatusLabel: Record<PartnerSchoolStatus, string> = {
  Trial: 'Prøveperiode',
  Paying: 'Betaler',
  Stopped: 'Stoppet',
}

const kroner = new Intl.NumberFormat('da-DK', { style: 'currency', currency: 'DKK' })

/** Amounts are in øre. */
export function formatOere(oere: number) {
  return kroner.format(oere / 100)
}

export function formatDate(iso: string) {
  return new Date(iso).toLocaleDateString('da-DK', {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    timeZone: 'Europe/Copenhagen',
  })
}

/** "2026-12" → "december 2026". */
export function formatMonth(month: string) {
  return new Date(`${month}-01`).toLocaleDateString('da-DK', {
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  })
}

/** The link behind a partner's QR code. Without days it gives the normal trial. */
export function partnerSignupLink(code: string, trialDays?: number) {
  const days = trialDays ? `&dage=${trialDays}` : ''
  return `${window.location.origin}/signup?ref=${encodeURIComponent(code)}${days}`
}

export function readPartnerLink(search: string) {
  const params = new URLSearchParams(search)
  const days = params.get('dage') ?? ''
  return {
    referralCode: params.get('ref'),
    referralTrialDays: /^\d{1,4}$/.test(days) ? Number(days) : undefined,
  }
}

/** The trial lengths a partner can pick from, up to the longest they may give. */
export function trialChoices(maxTrialDays: number) {
  return [...new Set([30, 60, 90, 120, 180, maxTrialDays])]
    .filter((days) => days <= maxTrialDays)
    .sort((a, b) => a - b)
}
