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

/** True when `label` contains `query`, both folded. An empty query matches nothing. */
export function matchesSearch(label: string, query: string): boolean {
  const q = foldForSearch(query.trim())
  return q !== '' && foldForSearch(label).includes(q)
}
