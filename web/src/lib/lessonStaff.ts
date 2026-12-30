/** Everyone on the lektion, in the order they are listed there. */
export const staffNames = (lesson: { staff?: { name: string }[] }) =>
  (lesson.staff ?? []).map((p) => p.name).join(', ')

/** The lektion's vikarer that week. Null when there is none. */
export const substituteNames = (lesson: { substituteNames?: string[] }) =>
  lesson.substituteNames?.join(' og ') || null
