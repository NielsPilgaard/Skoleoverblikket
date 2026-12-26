const SMALL_WORDS = new Set(['i', 'og', 'ved', 'på', 'for', 'af', 'under'])

/** "VORES FRISKOLE S/I" → "Vores Friskole": what a school calls itself, guessed from the CVR register. */
export function schoolNameFrom(legalName: string) {
  // The agreement is with the municipality, but that is not the school's name.
  if (/\bkommune$/i.test(legalName.trim())) return ''
  const name = legalName.trim().replace(/[\s,]+s\/i\.?$/i, '')
  if (name !== name.toUpperCase()) return name
  return name
    .toLowerCase()
    .split(' ')
    .map((word, i) =>
      i > 0 && SMALL_WORDS.has(word)
        ? word
        : word.replace(/(^|[-/(])(\p{L})/gu, (_, before, letter) => before + letter.toUpperCase())
    )
    .join(' ')
}
