import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { getApiV1SearchOptions } from '../../api/generated/@tanstack/react-query.gen'
import type { SearchHitDto, SearchHitKind } from '../../api/generated/types.gen'
import { useAuth } from '../../auth/useAuth'

const MIN_LENGTH = 2
const DEBOUNCE_MS = 150

export const searchKindLabel: Record<SearchHitKind, string> = {
  Class: 'Klasse',
  Staff: 'Medarbejder',
  Room: 'Lokale',
  Student: 'Elev',
}

/** The page a record hit opens. A class without a schema opens the class list. */
export function searchHitPath(hit: SearchHitDto): string {
  switch (hit.kind) {
    case 'Class':
      return hit.schemaId ? `/klasser/${hit.id}/skema/${hit.schemaId}` : '/klasser'
    case 'Staff':
      return `/medarbejdere/${hit.id}/skema`
    case 'Room':
      return `/lokaler/${hit.id}/skema`
    case 'Student':
      return `/elever/${hit.id}`
  }
}

/**
 * Klasser, medarbejdere, lokaler and elever matching the text, for staff and admins (parents and
 * board search pages only). Waits for two letters and a short pause in typing.
 */
export function useRecordSearch(query: string) {
  const { actingAs, isParent, isBoard } = useAuth()
  const enabled = actingAs === 'staff' && !isParent && !isBoard
  const trimmed = query.trim()
  const [debounced, setDebounced] = useState(trimmed)

  useEffect(() => {
    const timer = setTimeout(() => setDebounced(trimmed), DEBOUNCE_MS)
    return () => clearTimeout(timer)
  }, [trimmed])

  const active = enabled && trimmed.length >= MIN_LENGTH
  const { data, isFetching, isError } = useQuery({
    ...getApiV1SearchOptions({ query: { q: debounced } }),
    enabled: active && debounced.length >= MIN_LENGTH,
    placeholderData: keepPreviousData,
    staleTime: 30_000,
  })

  const pending = active && (debounced !== trimmed || isFetching)
  const failed = active && !pending && isError

  return {
    enabled,
    /** True once the text is long enough to search records. */
    active,
    hits: active && !failed ? (data ?? []) : [],
    /** True while the text typed hasn't been searched yet; the hits shown may be for earlier text. */
    pending,
    /** True when the search for the text typed failed. */
    failed,
  }
}
