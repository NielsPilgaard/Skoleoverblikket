import { ALL_SUBJECT_CATEGORIES, SUBJECT_CATEGORY_LABELS } from '../constants/subjects'
import type { CategoryShareDto, SubjectCategory } from '../api/client'
import { Select } from './ui/select'

/** A line being edited: the category may not be picked yet, and the percent may be empty. */
export interface CategoryShareDraft {
  category: SubjectCategory | ''
  percent: string
}

const total = (shares: CategoryShareDraft[]) =>
  shares.reduce((sum, s) => sum + (Number(s.percent) || 0), 0)

/** The shares to save, or null while they don't split the hours yet. The API has the same rule. */
export function toCategoryShares(shares: CategoryShareDraft[]): CategoryShareDto[] | null {
  const done = shares.flatMap(({ category, percent }) => {
    const value = Number(percent)
    return category && Number.isInteger(value) && value > 0 ? [{ category, percent: value }] : []
  })
  return done.length === shares.length && total(shares) === 100 ? done : null
}

function statusText(shares: CategoryShareDraft[]): string {
  const sum = total(shares)
  if (sum < 100) return `I alt ${sum} %. Der mangler ${100 - sum} %.`
  if (sum > 100) return `I alt ${sum} %. Det er ${sum - 100} % for meget.`
  if (shares.some((s) => !s.category)) return 'Vælg en kategori på hver linje.'
  return toCategoryShares(shares) ? 'I alt 100 %.' : 'Skriv hele procenter over 0 på hver linje.'
}

interface CategorySharesFieldProps {
  shares: CategoryShareDraft[]
  onChange: (shares: CategoryShareDraft[]) => void
}

/** Splits a fag's hours over several categories, e.g. projekt that is 60 % dansk and 40 % historie. */
export function CategorySharesField({ shares, onChange }: CategorySharesFieldProps) {
  const picked = shares.map((s) => s.category)
  const update = (index: number, change: Partial<CategoryShareDraft>) =>
    onChange(shares.map((s, i) => (i === index ? { ...s, ...change } : s)))

  return (
    <fieldset className="space-y-2" data-testid="category-shares">
      <legend className="text-sm font-bold text-gray-800 mb-1">Kategorier</legend>
      <p className="text-sm text-gray-600">
        Fx et projekt med både dansk og historie. Hver del tæller med i sit fag under Stå mål med.
      </p>
      {shares.map((share, i) => (
        <div key={i} className="flex flex-wrap sm:flex-nowrap items-center gap-2">
          <Select
            label={`Kategori ${i + 1}`}
            hideLabel
            className="w-full sm:flex-1 min-w-0"
            options={[
              { value: '', label: 'Vælg kategori...' },
              ...ALL_SUBJECT_CATEGORIES.filter(
                (c) => c === share.category || !picked.includes(c)
              ).map((c) => ({ value: c, label: SUBJECT_CATEGORY_LABELS[c] })),
            ]}
            value={share.category}
            onChange={(value) => update(i, { category: value as SubjectCategory | '' })}
            testId={`category-share-${i}`}
          />
          <input
            type="number"
            inputMode="numeric"
            min="1"
            max="99"
            value={share.percent}
            onChange={(e) => update(i, { percent: e.target.value })}
            onFocus={(e) => e.target.select()}
            aria-label={`Procent for kategori ${i + 1}`}
            data-testid={`category-percent-${i}`}
            className="w-20 h-11 px-3 border border-gray-300 rounded-lg text-base text-right focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
          />
          <span className="text-sm text-gray-600">%</span>
          {shares.length > 2 && (
            <button
              type="button"
              onClick={() => onChange(shares.filter((_, j) => j !== i))}
              aria-label={`Fjern kategori ${i + 1}`}
              className="min-h-11 px-3 text-sm text-red-600 hover:bg-red-50 rounded-lg transition-colors"
            >
              Fjern
            </button>
          )}
        </div>
      ))}
      <p
        role="status"
        data-testid="category-shares-status"
        className={`text-sm ${toCategoryShares(shares) ? 'text-gray-600' : 'text-red-600'}`}
      >
        {statusText(shares)}
      </p>
      <button
        type="button"
        onClick={() =>
          onChange([
            ...shares,
            { category: '', percent: String(Math.max(0, 100 - total(shares)) || '') },
          ])
        }
        className="min-h-11 text-sm font-medium text-brand-600 hover:text-brand-700"
      >
        + Tilføj kategori
      </button>
    </fieldset>
  )
}
