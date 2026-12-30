import { test, expect, type Locator, type Page } from '@playwright/test'
import { api } from './parents'
import { getISOWeek, getISOWeekYear, getPlanningDate, toIsoDate } from '../../src/utils/isoWeek'
import { createClassWithSchema, createTeacher, END, START } from './schemas'

// The schema builder is what schools buy the product for: Hanne adds lektioner, sees conflicts
// across klasser and fixes them. Every lærer, klasse and lokale here is new, so the conflicts the
// test checks can't involve data from other tests or earlier runs.

/** Opens the cell, fills the panel and saves. Leaves the lokale alone when `roomId` is undefined. */
async function saveLesson(page: Page, weekday: string, lesson: { courseId?: string; teacherId?: string; roomId?: string }) {
  await page.getByTestId(`schema-cell-${START}-${weekday}`).click()
  if (lesson.courseId) await page.getByTestId('slot-course-input').selectOption(lesson.courseId)
  if (lesson.teacherId) await page.getByTestId('slot-person-0').selectOption(lesson.teacherId)
  if (lesson.roomId !== undefined) await page.getByTestId('slot-room-input').selectOption(lesson.roomId)
  await page.getByTestId('slot-save').click()
  await expect(page.getByTestId('slot-save')).toBeHidden()
}

/** Drags with real pointer moves: dnd-kit only starts after a few pixels. */
async function drag(page: Page, from: Locator, to: Locator) {
  // The grid is locked while the previous move is saved, and raw pointer events don't wait for that.
  await expect(page.getByTestId('schema-grid')).toHaveJSProperty('inert', false)
  const [a, b] = [(await from.boundingBox())!, (await to.boundingBox())!]
  await page.mouse.move(a.x + a.width / 2, a.y + a.height / 2)
  await page.mouse.down()
  await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 10 })
  await page.mouse.up()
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

test('admin puts a lærer and a pædagog on a lektion, and finds a vikar for the pædagog', async ({ page }) => {
  await page.goto('/dashboard')
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Projekt ${stamp}`
  const vikar = `Vikar ${stamp}`
  const vikarId = await createTeacher(page, vikar)
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const main = `Maja ${stamp}`
  const mainId = await createTeacher(page, main)
  const extra = `Erik ${stamp}`
  const extraId = (
    await api<{ id: string }>(page, 'POST', '/staff', {
      name: extra,
      email: `erik-${stamp}@testskole.dk`,
      role: 'Aide',
    })
  ).id
  const klass = await createClassWithSchema(page, `E2E projekt ${stamp}`)
  const cell = page.getByTestId(`schema-cell-${START}-Monday`)

  await page.goto(klass.url)
  await cell.click()
  await page.getByTestId('slot-course-input').selectOption(courseId)
  await page.getByTestId('slot-person-0').selectOption(mainId)
  await page.getByTestId('slot-add-person').click()
  const second = page.getByTestId('slot-person-1')
  // Nobody can be picked twice.
  await expect(second.locator(`option[value="${mainId}"]`)).toHaveCount(0)
  await second.selectOption(extraId)
  await page.getByTestId('slot-save').click()
  await expect(cell).toContainText(`${main}, ${extra}`)

  // Saving with a staff list from before the pædagog was added must not take them off.
  const staffList = /\/api\/v1\/staff$/
  await page.route(staffList, async (route) => {
    const response = await route.fetch()
    const staff = (await response.json()) as { id: string }[]
    await route.fulfill({ response, json: staff.filter((s) => s.id !== extraId) })
  })
  await page.goto(klass.url)
  await cell.click()
  await expect(second).toHaveValue(extraId)
  await page.getByTestId('slot-save').click()
  await expect(page.getByTestId('slot-save')).toBeHidden()
  await expect(cell).toContainText(`${main}, ${extra}`)
  await page.unroute(staffList)

  await page.goto(`/medarbejdere/${extraId}/skema`)
  await expect(page.getByTestId(`staff-schedule-cell-${START}-${END}-Monday`)).toContainText(course, { timeout: 15_000 })

  // In a coming week the pædagog is away. The vikar covers them, not the lærer.
  await page.goto(`/klasser/${klass.classId}/ugeplan`)
  const lesson = page.locator('[data-testid^="weekplan-slot-"]')
  await expect(page.getByTestId('weekplan-grid')).toBeVisible({ timeout: 15_000 })
  const planningDay = getPlanningDate()
  for (let ahead = 1, open = false; !open; ahead++) {
    // A lektion on a school holiday can't be opened.
    const date = new Date(planningDay.getTime() + ahead * 7 * 86_400_000)
    const week = `isoYear=${getISOWeekYear(date)}&isoWeek=${getISOWeek(date)}`
    const plan = await api<{ isHolidayWeek: boolean; holidayDays: { weekday: string }[] }>(
      page,
      'GET',
      `/classes/${klass.classId}/week-plan?${week}`
    )
    open = !plan.isHolidayWeek && !plan.holidayDays.some((h) => h.weekday === 'Monday')
    const loaded = page.waitForResponse((r) => r.url().includes(`week-plan?${week}`))
    await page.getByTestId('weekplan-next-week').click()
    await loaded
  }
  await lesson.click()
  await page.getByTestId('assign-substitute-button').click()
  const panel = page.getByTestId('assign-substitute-panel')
  await expect(panel.getByTestId(`assign-staff-${vikarId}`)).toBeHidden()
  await panel.getByTestId(`absent-person-${extraId}`).check()
  await panel.getByTestId(`assign-staff-${vikarId}`).click()
  await expect(panel).toBeHidden()
  await page.getByTestId('assign-substitute-button').click()
  await expect(page.getByTestId(`current-substitute-${extraId}`)).toContainText(`${vikar} er vikar for ${extra}`)
  await expect(page.getByTestId(`current-substitute-${mainId}`)).toBeHidden()

  // Taken off the lektion, they no longer need a vikar, and the page says who to tell.
  await page.goto(klass.url)
  await cell.click()
  await expect(second).toHaveValue(extraId)
  await page.getByTestId('slot-person-remove-1').click()
  await page.getByTestId('slot-save').click()
  await expect(page.getByTestId('schema-removed-substitutes')).toContainText(`${vikar}, mandag`)
  await expect(cell).not.toContainText(extra)
  await expect(cell).toContainText(main)
})

test('a skema without dates is active, and new dates update the conflicts', async ({ page }) => {
  await page.goto('/dashboard')
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: `Periode ${stamp}` })).id
  const teacher = `Lærer P ${stamp}`
  const teacherId = await createTeacher(page, teacher)
  const ending = await createClassWithSchema(page, `E2E slutter ${stamp}`)
  const undated = await createClassWithSchema(page, `E2E udateret ${stamp}`)
  const now = new Date()
  const nextMonth = (day: number) => toIsoDate(new Date(now.getFullYear(), now.getMonth() + 1, day))
  for (const [klass, endDate] of [
    [ending, nextMonth(1)],
    [undated, null],
  ] as const) {
    const url = `/classes/${klass.classId}/schemas/${klass.schemaId}`
    await api(page, 'PUT', `${url}/daterange`, { startDate: null, endDate })
    await api(page, 'PUT', `${url}/slots`, { timeSlotId: klass.timeSlotId, weekday: 'Monday', courseId, staffIds: [teacherId] })
  }

  await page.goto(undated.url)
  const conflicts = page.getByTestId('schema-conflicts')
  await expect(conflicts).toContainText(teacher, { timeout: 15_000 })
  await expect(page.getByTestId('schema-active')).toBeVisible()

  // It now starts after the other one has ended.
  await page.getByTestId('schema-dates-edit').click()
  const start = page.getByTestId('schema-start-date')
  await start.getByTestId('date-picker-toggle').click()
  await start.getByTestId('date-picker-next-month').click()
  await start.getByTestId(`date-picker-day-${nextMonth(15)}`).click()
  await page.getByTestId('schema-dates-save').click()
  await expect(conflicts).toBeHidden()
  await expect(page.getByTestId('schema-active')).toBeHidden()
})

test('a new lektionsstruktur keeps the lektioner, and asks before it deletes any', async ({ page }) => {
  await page.goto('/dashboard')
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Struktur ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const teacherId = await createTeacher(page, `Lærer S ${stamp}`)
  const klass = await createClassWithSchema(page, `E2E struktur ${stamp}`)
  await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
    timeSlotId: klass.timeSlotId,
    weekday: 'Monday',
    courseId,
    staffIds: [teacherId],
  })
  const monday = page.getByTestId(`schema-cell-${START}-Monday`)
  const dialog = page.getByTestId('delete-lessons-dialog')
  const structureUrl = `/klasser/${klass.classId}/schemas/${klass.schemaId}/lektioner`

  // Nothing is lost, so it saves without asking.
  await page.goto(structureUrl)
  await page.getByTestId('schema-save-timeslots').click()
  await expect(page.getByTestId('schema-timeslots-saved')).toBeVisible({ timeout: 15_000 })
  await expect(dialog).toBeHidden()
  await page.goto(klass.url)
  await expect(monday).toContainText(course, { timeout: 15_000 })

  // 40 minutes instead of 45: the lektion has no matching time. Cancel keeps it.
  await page.goto(structureUrl)
  await page.getByTestId('schema-lesson-duration').fill('40')
  await page.getByTestId('schema-save-timeslots').click()
  await expect(dialog).toContainText('1 lektion', { timeout: 15_000 })
  await page.getByTestId('delete-lessons-cancel').click()
  await expect(dialog).toBeHidden()
  await page.goto(klass.url)
  await expect(monday).toContainText(course, { timeout: 15_000 })

  await page.goto(structureUrl)
  await page.getByTestId('schema-lesson-duration').fill('40')
  await page.getByTestId('schema-save-timeslots').click()
  await page.getByTestId('delete-lessons-confirm').click()
  await expect(page.getByTestId('schema-timeslots-saved')).toBeVisible({ timeout: 15_000 })
  await page.goto(klass.url)
  await expect(monday).toBeVisible({ timeout: 15_000 })
  await expect(monday).not.toContainText(course)
})

test('dragging a lektion moves it, swaps it with another, and puts it back when the save fails', async ({ page }) => {
  await page.goto('/dashboard')
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const teacher = `Lærer F ${stamp}`
  const teacherId = await createTeacher(page, teacher)
  const klass = await createClassWithSchema(page, `E2E flyt ${stamp}`)
  const [dansk, idraet] = [`Dansk ${stamp}`, `Idræt ${stamp}`]
  for (const [name, weekday] of [
    [dansk, 'Monday'],
    [idraet, 'Tuesday'],
  ]) {
    const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name })).id
    await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
      timeSlotId: klass.timeSlotId,
      weekday,
      courseId,
      staffIds: [teacherId],
    })
  }
  const cell = (weekday: string) => page.getByTestId(`schema-cell-${START}-${weekday}`)
  const saved = () => page.waitForResponse((r) => r.url().endsWith('/move') && r.ok())

  // A vikar on Monday's lektion next week.
  const vikar = `Vikar ${stamp}`
  const { slots } = await api<{ slots: { id: string; weekday: string }[] }>(
    page,
    'GET',
    `/classes/${klass.classId}/schemas/${klass.schemaId}`
  )
  const nextWeek = new Date(Date.now() + 7 * 86_400_000)
  const covered = await api<{ id: string; weekPlanId: string }>(
    page,
    'PUT',
    `/classes/${klass.classId}/week-plan/slots?isoYear=${getISOWeekYear(nextWeek)}&isoWeek=${getISOWeek(nextWeek)}`,
    { schemaSlotId: slots.find((s) => s.weekday === 'Monday')!.id }
  )
  await api(page, 'PUT', `/week-plans/${covered.weekPlanId}/slots/${covered.id}/substitute`, {
    absentStaffId: teacherId,
    substituteId: await createTeacher(page, vikar),
  })

  await page.goto(klass.url)
  await expect(cell('Monday')).toContainText(dansk, { timeout: 15_000 })

  // Move to an empty cell.
  let response = saved()
  await drag(page, cell('Monday'), cell('Thursday'))
  await response
  await expect(cell('Thursday')).toContainText(dansk)
  await expect(cell('Monday')).not.toContainText(dansk)

  // The vikar was booked for the old time, so the page says who needs to know until it is closed.
  const removed = page.getByTestId('schema-removed-substitutes')
  await expect(removed).toContainText(`${vikar}, mandag`)

  // Swap with the lektion in a taken cell.
  response = saved()
  await drag(page, cell('Thursday'), cell('Tuesday'))
  await response
  await expect(cell('Tuesday')).toContainText(dansk)
  await expect(cell('Thursday')).toContainText(idraet)
  await expect(removed).toBeVisible()
  await page.getByTestId('schema-removed-substitutes-close').click()
  await expect(removed).toBeHidden()
  await page.reload()
  await expect(cell('Tuesday')).toContainText(dansk, { timeout: 15_000 })
  await expect(cell('Thursday')).toContainText(idraet)

  // A failed save puts it back and says so.
  await page.route('**/move', (route) => route.fulfill({ status: 500, json: { title: 'Fejl', status: 500 } }))
  await drag(page, cell('Tuesday'), cell('Friday'))
  await expect(page.getByTestId('schema-move-error')).toBeVisible()
  await expect(cell('Tuesday')).toContainText(dansk)
  await expect(cell('Friday')).not.toContainText(dansk)
  await saveLesson(page, 'Tuesday', {})
  await expect(page.getByTestId('schema-move-error')).toBeHidden()
  await page.unroute('**/move')
  await page.reload()
  await expect(cell('Tuesday')).toContainText(dansk, { timeout: 15_000 })
})
