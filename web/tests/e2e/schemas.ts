import type { Page } from '@playwright/test'
import { api } from './parents'

// Arrange helpers for specs that need a klasse with an active schema.

export const START = '08:00'
export const END = '08:45'

/** A klasse with an active schema (last year to next year) and one time slot. */
export async function createClassWithSchema(admin: Page, name: string) {
  const klass = await api<{ id: string }>(admin, 'POST', '/classes', { name, gradeLevel: 5 })
  const schema = await api<{ id: string }>(admin, 'POST', `/classes/${klass.id}/schemas`, { name: 'Skema' })
  const year = new Date().getFullYear()
  await api(admin, 'PUT', `/classes/${klass.id}/schemas/${schema.id}/daterange`, {
    startDate: `${year - 1}-01-01`,
    endDate: `${year + 1}-12-31`,
  })
  const [timeSlot] = await api<{ id: string }[]>(admin, 'PUT', `/classes/${klass.id}/schemas/${schema.id}/time-slots`, [
    { sortOrder: 1, startTime: START, endTime: END, label: '1.' },
  ])
  return { classId: klass.id, schemaId: schema.id, timeSlotId: timeSlot.id, url: `/klasser/${klass.id}/skema/${schema.id}` }
}

export async function createTeacher(admin: Page, name: string) {
  const email = `${name.toLowerCase().replace(/\W+/g, '-')}@testskole.dk`
  return (await api<{ id: string }>(admin, 'POST', '/staff', { name, email, role: 'Teacher' })).id
}

/** The same lektion every day, Monday to Friday, in the klasse's time slot. */
export async function addDailyLesson(
  admin: Page,
  klass: { classId: string; schemaId: string; timeSlotId: string },
  courseId: string,
  teacherId: string
) {
  for (const weekday of ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday']) {
    await api(admin, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
      timeSlotId: klass.timeSlotId,
      weekday,
      courseId,
      staffIds: [teacherId],
    })
  }
}
