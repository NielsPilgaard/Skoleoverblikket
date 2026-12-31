import type { CourseDto, SubjectCategory } from '../api/client'

export const SUBJECT_CATEGORY_LABELS: Record<SubjectCategory, string> = {
  Dansk: 'Dansk',
  Matematik: 'Matematik',
  Engelsk: 'Engelsk',
  Naturfag: 'Naturfag',
  Historie: 'Historie',
  Musik: 'Musik',
  Idraet: 'Idræt',
  Kristendomskundskab: 'Kristendomskundskab',
  Billedkunst: 'Billedkunst',
  HaandvaerkOgDesign: 'Håndværk og design',
  Tysk: 'Tysk',
  Fransk: 'Fransk',
  Geografi: 'Geografi',
  Biologi: 'Biologi',
  FysikKemi: 'Fysik/kemi',
  Samfundsfag: 'Samfundsfag',
  Madkundskab: 'Madkundskab',
  Fri: 'Fri/brugerdefineret',
}

export const ALL_SUBJECT_CATEGORIES = Object.keys(SUBJECT_CATEGORY_LABELS) as SubjectCategory[]

/** "Dansk", or "Dansk 60 %, Historie 40 %" for a fag that counts towards several. Empty for none. */
export function courseCategoryLabel(course: CourseDto): string {
  if (course.category) return SUBJECT_CATEGORY_LABELS[course.category]
  return (course.categoryShares ?? [])
    .map((s) => `${SUBJECT_CATEGORY_LABELS[s.category]} ${s.percent}\u00a0%`)
    .join(', ')
}
