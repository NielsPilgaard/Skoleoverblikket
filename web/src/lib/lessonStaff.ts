interface TaughtLesson {
  teacherName?: string | null
  extraTeachers?: { name: string }[]
}

/** Everyone who teaches the lektion, the main lærer first. */
export const teacherNames = (lesson: TaughtLesson) =>
  [lesson.teacherName, ...(lesson.extraTeachers ?? []).map((t) => t.name)].filter(
    (n) => !!n
  ) as string[]

interface CoveredLesson {
  substituteTeacherName?: string | null
  substituteAideName?: string | null
  extraSubstituteNames?: string[]
}

/** The lektion's vikarer that week, each once. Null when there is none. */
export const substituteNames = (lesson: CoveredLesson) =>
  [
    ...new Set(
      [
        lesson.substituteTeacherName,
        lesson.substituteAideName,
        ...(lesson.extraSubstituteNames ?? []),
      ].filter(Boolean)
    ),
  ].join(' og ') || null
