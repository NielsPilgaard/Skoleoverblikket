import { test, expect, type Page } from '@playwright/test'
import { api } from './parents'

// The schema builder is what schools buy the product for: Hanne adds lektioner, sees conflicts
// across klasser and fixes them. Every lærer, klasse and lokale here is new, so the conflicts the
// test checks can't involve data from other tests or earlier runs.

const START = '08:00'
const END = '08:45'

/** A klasse with an active schema (last year to next year) and one time slot. */
async function createClassWithSchema(admin: Page, name: string) {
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

async function createTeacher(admin: Page, name: string) {
  const email = `${name.toLowerCase().replace(/\W+/g, '-')}@testskole.dk`
  return (await api<{ id: string }>(admin, 'POST', '/staff', { name, email, role: 'Teacher' })).id
}

/** Opens the cell, fills the panel and saves. Leaves the lokale alone when `roomId` is undefined. */
async function saveLesson(page: Page, weekday: string, lesson: { courseId?: string; teacherId?: string; roomId?: string }) {
  await page.getByTestId(`schema-cell-${START}-${weekday}`).click()
  if (lesson.courseId) await page.getByTestId('slot-course-input').selectOption(lesson.courseId)
  if (lesson.teacherId) await page.getByTestId('slot-teacher-input').selectOption(lesson.teacherId)
  if (lesson.roomId !== undefined) await page.getByTestId('slot-room-input').selectOption(lesson.roomId)
  await page.getByTestId('slot-save').click()
  await expect(page.getByTestId('slot-save')).toBeHidden()
}

test('admin adds, edits and deletes lektioner, and a double-booked lærer shows as a conflict', async ({ page }) => {
  test.setTimeout(120_000)
  await page.goto('/dashboard')

  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Natur ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const teacherA = `Lærer A ${stamp}`
  const teacherAId = await createTeacher(page, teacherA)
  const teacherB = `Lærer B ${stamp}`
  const teacherBId = await createTeacher(page, teacherB)
  const room = `Lokale ${stamp}`
  const roomId = (await api<{ id: string }>(page, 'POST', '/rooms', { name: room })).id
  const roomB = `Lokale B ${stamp}`
  const roomBId = (await api<{ id: string }>(page, 'POST', '/rooms', { name: roomB })).id
  const first = await createClassWithSchema(page, `E2E skema A ${stamp}`)
  const second = await createClassWithSchema(page, `E2E skema B ${stamp}`)

  // Add a lektion through the panel. It shows in the builder and is still there after a reload.
  await page.goto(first.url)
  await saveLesson(page, 'Monday', { courseId, teacherId: teacherAId, roomId })
  const monday = page.getByTestId(`schema-cell-${START}-Monday`)
  await expect(monday).toContainText(course)
  await expect(monday).toContainText(teacherA)
  await page.reload()
  await expect(monday).toContainText(course, { timeout: 15_000 })
  await expect(monday).toContainText(room)

  // The same lektion shows on the lærer's and the lokale's schedule.
  await page.goto(`/medarbejdere/${teacherAId}/skema`)
  await expect(page.getByTestId(`staff-schedule-cell-${START}-${END}-Monday`)).toContainText(course, {
    timeout: 15_000,
  })
  await page.goto(`/lokaler/${roomId}/skema`)
  await expect(page.getByTestId(`room-schedule-cell-${START}-${END}-Monday`)).toContainText(course, {
    timeout: 15_000,
  })

  // Lærer A in the same slot in another klasse is a conflict that names the lærer. Picking lærer B
  // fixes it. The lokale stays empty, so only the lærer can clash.
  await page.goto(second.url)
  await saveLesson(page, 'Monday', { courseId, teacherId: teacherAId })
  const conflicts = page.getByTestId('schema-conflicts')
  await expect(conflicts).toContainText(teacherA)
  await saveLesson(page, 'Monday', { teacherId: teacherBId })
  await expect(conflicts).toBeHidden()
  await expect(page.getByTestId(`schema-cell-${START}-Monday`)).toContainText(teacherB)

  // Edit: move the lektion to lokale B. Delete the one in the first klasse. Both survive a reload.
  await saveLesson(page, 'Monday', { roomId: roomBId })
  await page.reload()
  await expect(page.getByTestId(`schema-cell-${START}-Monday`)).toContainText(roomB, { timeout: 15_000 })
  await expect(conflicts).toBeHidden()

  await page.goto(first.url)
  await monday.click()
  await page.getByTestId('slot-delete').click()
  await expect(page.getByTestId('slot-delete')).toBeHidden()
  await expect(monday).not.toContainText(course)
  await page.reload()
  await expect(page.getByTestId(`schema-cell-${START}-Tuesday`)).toBeVisible({ timeout: 15_000 })
  await expect(monday).not.toContainText(course)
})

test('a lærer sees their lektion on a phone without sideways scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/dashboard')

  // /mig/skema shows the logged-in user's schedule, so the lærer is the seeded admin's staff row.
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Mobil ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const me = await api<{ id: string }>(page, 'GET', '/staff/me')
  const klass = await createClassWithSchema(page, `E2E mobil ${stamp}`)
  await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
    timeSlotId: klass.timeSlotId,
    weekday: 'Wednesday',
    courseId,
    teacherId: me.id,
  })

  await page.goto('/mig/skema')
  const grid = page.getByTestId('my-schedule-grid')
  await expect(grid).toContainText(course, { timeout: 15_000 })
  // The page doesn't scroll sideways. The week table scrolls inside its own box, as on every
  // schedule view, so that box isn't checked.
  const main = page.getByTestId('app-main')
  expect(await main.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0)
  expect(await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)).toBeLessThanOrEqual(0)
})
