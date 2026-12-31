import { useId, useState } from 'react'
import { Modal } from '../components/Modal'
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query'
import {
  getApiV1CoursesOptions,
  getApiV1CoursesQueryKey,
  postApiV1CoursesMutation,
  putApiV1CoursesByIdMutation,
  deleteApiV1CoursesByIdMutation,
} from '../api/generated/@tanstack/react-query.gen'
import type { CourseDto, SubjectCategory } from '../api/client'
import { usePageTitle } from '../hooks/usePageTitle'
import { useAuth } from '../auth/useAuth'
import {
  SUBJECT_CATEGORY_LABELS,
  ALL_SUBJECT_CATEGORIES,
  courseCategoryLabel,
} from '../constants/subjects'
import {
  CategorySharesField,
  toCategoryShares,
  type CategoryShareDraft,
} from '../components/CategorySharesField'
import { DataTable } from '../components/ui/list'
import { Select } from '../components/ui/select'

const COURSE_COLOR_PALETTE = [
  { value: '#3b82f6', name: 'Blå' },
  { value: '#8b5cf6', name: 'Lilla' },
  { value: '#14b8a6', name: 'Blågrøn' },
  { value: '#f97316', name: 'Orange' },
  { value: '#ec4899', name: 'Pink' },
  { value: '#6366f1', name: 'Indigo' },
  { value: '#06b6d4', name: 'Cyan' },
  { value: '#eab308', name: 'Gul' },
  { value: '#84cc16', name: 'Limegrøn' },
  { value: '#f43f5e', name: 'Rosa' },
  { value: '#10b981', name: 'Smaragdgrøn' },
  { value: '#f59e0b', name: 'Rav' },
]

interface CourseModalProps {
  initial?: CourseDto
  onClose: () => void
  onSaved: () => void
}

function CourseModal({ initial, onClose, onSaved }: CourseModalProps) {
  const qc = useQueryClient()
  const fieldId = useId()
  const [name, setName] = useState(initial?.name ?? '')
  const [description, setDescription] = useState(initial?.description ?? '')
  const [color, setColor] = useState<string | null>(initial?.color ?? null)
  const [category, setCategory] = useState<SubjectCategory | ''>(initial?.category ?? '')
  // Null while the fag counts towards one category, as most do.
  const [shares, setShares] = useState<CategoryShareDraft[] | null>(
    initial?.categoryShares?.length
      ? initial.categoryShares.map((s) => ({ category: s.category, percent: String(s.percent) }))
      : null
  )
  const categoryShares = shares && toCategoryShares(shares)
  const canSave = !!name.trim() && (!shares || !!categoryShares)

  const createMutation = useMutation({
    ...postApiV1CoursesMutation(),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: getApiV1CoursesQueryKey() })
      onSaved()
    },
  })
  const updateMutation = useMutation({
    ...putApiV1CoursesByIdMutation(),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: getApiV1CoursesQueryKey() })
      onSaved()
    },
  })
  const isPending = createMutation.isPending || updateMutation.isPending
  const isError = createMutation.isError || updateMutation.isError

  function handleSave() {
    if (!canSave || isPending) return
    const body = {
      name,
      description: description || null,
      color,
      category: shares ? undefined : category || undefined,
      categoryShares,
    }
    if (initial) {
      updateMutation.mutate({ path: { id: initial.id }, body })
    } else {
      createMutation.mutate({ body })
    }
  }

  return (
    <Modal
      isOpen
      onClose={onClose}
      title={initial ? 'Rediger fag' : 'Opret fag'}
      contentClassName="bg-white rounded-2xl shadow-xl w-full max-w-md flex flex-col max-h-[90dvh]"
    >
      <div className="px-6 py-5 space-y-4 flex-1 min-h-0 overflow-y-auto">
        <div>
          <label
            htmlFor={`${fieldId}-name`}
            className="block text-sm font-medium text-gray-700 mb-1"
          >
            Navn *
          </label>
          <input
            id={`${fieldId}-name`}
            data-testid="course-name"
            required
            value={name}
            onChange={(e) => setName(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault()
                handleSave()
              }
            }}
            placeholder="fx Matematik"
            className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
          />
        </div>
        <div>
          <label
            htmlFor={`${fieldId}-description`}
            className="block text-sm font-medium text-gray-700 mb-1"
          >
            Beskrivelse
          </label>
          <input
            id={`${fieldId}-description`}
            value={description}
            onChange={(e) => setDescription(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault()
                handleSave()
              }
            }}
            placeholder="Valgfri beskrivelse"
            className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 focus:border-transparent"
          />
        </div>
        <div>
          {shares ? (
            <CategorySharesField shares={shares} onChange={setShares} />
          ) : (
            <Select
              label="Kategori"
              options={[
                { value: '', label: '— Ingen kategori —' },
                ...ALL_SUBJECT_CATEGORIES.map((c) => ({
                  value: c,
                  label: SUBJECT_CATEGORY_LABELS[c],
                })),
              ]}
              value={category}
              onChange={(value) => setCategory(value as SubjectCategory | '')}
              testId="course-category"
            />
          )}
          <button
            type="button"
            onClick={() => {
              if (shares) {
                setCategory(shares[0].category)
                setShares(null)
              } else {
                setShares([
                  { category, percent: '50' },
                  { category: '', percent: '50' },
                ])
              }
            }}
            data-testid="course-split-toggle"
            className="min-h-11 text-sm font-medium text-brand-600 hover:text-brand-700"
          >
            {shares ? 'Brug kun én kategori' : 'Fordel timerne på flere fag'}
          </button>
        </div>
        <fieldset>
          <legend className="block text-sm font-medium text-gray-700 mb-2">Farve</legend>
          <div className="flex flex-wrap gap-2">
            {COURSE_COLOR_PALETTE.map(({ value: c, name: colorName }) => (
              <button
                key={c}
                type="button"
                onClick={() => setColor(color === c ? null : c)}
                aria-label={colorName}
                aria-pressed={color === c}
                className="w-7 h-7 rounded-full border-2 transition-transform hover:scale-110"
                style={{
                  backgroundColor: c,
                  borderColor: color === c ? '#111827' : 'transparent',
                  outline: color === c ? '2px solid white' : 'none',
                  outlineOffset: '-3px',
                }}
                title={colorName}
              />
            ))}
            {color && (
              <button
                type="button"
                onClick={() => setColor(null)}
                className="w-7 h-7 rounded-full border border-gray-300 flex items-center justify-center text-gray-400 hover:text-gray-600 text-xs"
                title="Fjern farve"
                aria-label="Fjern farve"
              >
                <span aria-hidden="true">✕</span>
              </button>
            )}
          </div>
        </fieldset>
        {isError && <p className="text-sm text-red-600">Der opstod en fejl. Prøv igen.</p>}
      </div>
      <div className="px-6 py-4 border-t border-gray-100 flex justify-end gap-3">
        <button
          type="button"
          onClick={onClose}
          className="px-4 py-2 text-sm text-gray-600 hover:text-gray-900"
        >
          Annuller
        </button>
        <button
          type="button"
          onClick={handleSave}
          disabled={!canSave || isPending}
          data-testid="course-save"
          className="px-4 py-2 text-sm bg-brand-600 text-white rounded-lg hover:bg-brand-700 disabled:opacity-50 disabled:cursor-not-allowed transition-colors"
        >
          {isPending ? 'Gemmer...' : 'Gem'}
        </button>
      </div>
    </Modal>
  )
}

export default function CoursesPage() {
  usePageTitle('Fag')
  const { isAdmin } = useAuth()
  const qc = useQueryClient()
  const [showCreate, setShowCreate] = useState(false)
  const [editingCourse, setEditingCourse] = useState<CourseDto | null>(null)

  const { data: courses, isLoading, isError, refetch } = useQuery(getApiV1CoursesOptions())

  const deleteMutation = useMutation({
    ...deleteApiV1CoursesByIdMutation(),
    onSuccess: () => qc.invalidateQueries({ queryKey: getApiV1CoursesQueryKey() }),
  })

  return (
    <div className="p-6 lg:p-8 max-w-4xl mx-auto space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="font-display text-2xl font-semibold text-gray-900">Fag</h1>
          <p className="mt-1 text-sm text-gray-500">Administrer skolens fag</p>
        </div>
        {isAdmin && (
          <button
            onClick={() => setShowCreate(true)}
            data-testid="course-create"
            className="flex items-center gap-2 min-h-11 sm:min-h-0 px-4 py-2 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors"
          >
            <svg
              width="16"
              height="16"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="2.5"
            >
              <line x1="12" y1="5" x2="12" y2="19" />
              <line x1="5" y1="12" x2="19" y2="12" />
            </svg>
            Opret fag
          </button>
        )}
      </div>

      {isError && (
        <div className="bg-red-50 border border-red-200 rounded-xl p-5 flex items-center justify-between">
          <p className="text-red-700 text-sm font-medium">Kunne ikke hente fag</p>
          <button
            onClick={() => refetch()}
            className="text-sm px-3 py-1.5 bg-red-100 text-red-700 rounded-lg"
          >
            Prøv igen
          </button>
        </div>
      )}

      <DataTable
        items={courses}
        isLoading={isLoading}
        caption="Fag"
        testId="course-list"
        rowKey={(c) => c.id ?? c.name}
        noun={{ one: 'fag', other: 'fag' }}
        searchText={(c) => `${c.name} ${courseCategoryLabel(c)} ${c.description ?? ''}`}
        searchPlaceholder="Søg efter fag"
        empty={<p>Ingen fag oprettet endnu</p>}
        columns={[
          {
            key: 'name',
            header: 'Navn',
            sortValue: (c) => c.name,
            cell: (c) => (
              <span className="flex items-center gap-2">
                {c.color ? (
                  <span
                    className="inline-block w-3 h-3 rounded-full shrink-0"
                    style={{ backgroundColor: c.color }}
                  />
                ) : (
                  <span className="inline-block w-3 h-3 rounded-full shrink-0 bg-gray-200" />
                )}
                {c.name}
              </span>
            ),
          },
          {
            key: 'category',
            header: 'Kategori',
            sortValue: courseCategoryLabel,
            cell: (c) => courseCategoryLabel(c) || '—',
          },
          { key: 'description', header: 'Beskrivelse', cell: (c) => c.description ?? '—' },
        ]}
        actions={
          isAdmin
            ? (c) => [
                { label: 'Rediger', onClick: () => setEditingCourse(c) },
                {
                  label: 'Slet',
                  variant: 'danger',
                  onClick: () => {
                    if (confirm(`Slet faget "${c.name}"?`))
                      deleteMutation.mutate({ path: { id: c.id } })
                  },
                },
              ]
            : undefined
        }
      />

      {showCreate && (
        <CourseModal onClose={() => setShowCreate(false)} onSaved={() => setShowCreate(false)} />
      )}
      {editingCourse && (
        <CourseModal
          initial={editingCourse}
          onClose={() => setEditingCourse(null)}
          onSaved={() => setEditingCourse(null)}
        />
      )}
    </div>
  )
}
