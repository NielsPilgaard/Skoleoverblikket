/**
 * Folds text for matching a search: lower case, accents dropped (é → e), while æ, ø and å stay
 * themselves, and "aa" counts as "å" so "aarsrul" finds Årsrul.
 */
export function foldForSearch(text: string): string {
  return text
    .normalize('NFC')
    .toLocaleLowerCase('da')
    .replace(/aa/g, 'å')
    .split(/([æøå])/)
    .map((part) => (/^[æøå]$/.test(part) ? part : part.normalize('NFD').replace(/\p{M}/gu, '')))
    .join('')
}

/** Shorter words match labels only: "fr" would start half the keywords. */
const MIN_KEYWORD_LENGTH = 3

/** A page in the search: its label and the other words people use for it. */
interface SearchablePage {
  label: string
  keywords?: readonly string[]
}

/**
 * Pages matching the text, best first: the label starts with it, the label contains it, then pages
 * where each word typed is in the label or, from three letters, starts a keyword ("syg" finds
 * Vikardækning by "sygemelding"). Equal matches keep the order given. Empty text matches nothing.
 */
export function searchPages<T extends SearchablePage>(pages: readonly T[], query: string): T[] {
  const q = foldForSearch(query.trim())
  if (q === '') return []
  const typed = q.split(/\s+/)
  const ranked: { page: T; rank: number }[] = []
  for (const page of pages) {
    const label = foldForSearch(page.label)
    if (label.startsWith(q)) ranked.push({ page, rank: 0 })
    else if (label.includes(q)) ranked.push({ page, rank: 1 })
    else {
      const words = (page.keywords ?? []).flatMap((k) => foldForSearch(k).split(/\s+/))
      const found = (t: string) =>
        label.includes(t) || (t.length >= MIN_KEYWORD_LENGTH && words.some((w) => w.startsWith(t)))
      if (typed.every(found)) {
        ranked.push({ page, rank: 2 })
      }
    }
  }
  return ranked.sort((a, b) => a.rank - b.rank).map((r) => r.page)
}
