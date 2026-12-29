import { createFeedback, type Feedback } from '@kupro/feedback'

/** Kupro only accepts reports from the production site, so dev, e2e and staging leave the widget out. */
export const feedbackEnabled = window.location.hostname === 'app.skoleoverblikket.dk'

let widget: Feedback | undefined

/**
 * Starts the Kupro feedback widget and returns its cleanup. Layout marks its root `data-sensitive`:
 * the copy of a report that Kupro's members and AI agents see then has no readable page text.
 */
export function startFeedback(): (() => void) | undefined {
  if (!feedbackEnabled) return
  const started = createFeedback({
    endpoint: 'https://app.kupro.dk/api/v1/feedback',
    // Publishable: it can only send reports, and only from the sites allowed in Kupro.
    key: 'kfb_pub_2SdA4j4bPoRiDIZCpnqHbJ7T',
    locale: 'da',
    theme: 'light',
    // Opened from the menu: a floating button would cover "Send" and "Gem fremmøde" on phones.
    trigger: 'none',
    // Kupro's own texts say "sidens administratorer", which here reads as the school's admins.
    strings: {
      sent: 'Sendes med: skærmbilledet (med sidens tekst skjult, og det fulde kun til Skoleoverblikkets ejer), dine seneste klik og sideskift (aldrig det du har skrevet), din browser og skærmstørrelse.',
      screenshotCopies:
        'Kopien ovenfor, og en, hvor intet er skjult, som kun Skoleoverblikkets ejer kan åbne.',
    },
  })
  widget = started
  return () => started.destroy()
}

/** Takes the screenshot and opens the dialog, once a closing menu is off the screen. */
export function openFeedback() {
  setTimeout(() => void widget?.open())
}
