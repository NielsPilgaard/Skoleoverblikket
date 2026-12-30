import { test, expect } from '@playwright/test'
import { api } from './parents'
import { signUpSchool } from './schools'

// The whole-school import from Untis. Reading, matching and what is saved are covered by ScheduleImportTests
// in the API; this is the path through the screens. A school of its own, since the import needs the school's
// lesson times, which Debugskolen doesn't have.
test.use({ storageState: { cookies: [], origins: [] } })

type Lesson = { id: string; weekday: string }

const txt = (name: string, text: string) => ({ name, mimeType: 'text/plain', buffer: Buffer.from(text) })
const NAMES = [txt('GPU004.TXT', '"MHJ","Mette Holm Jensen"\n'), txt('GPU006.TXT', '"DA","Dansk"\n')]
const MONDAY = '12,"3A","MHJ","DA","",1,1,,\n'
const TUESDAY = '13,"3A","MHJ","DA","",2,1,,\n'

test('admin imports the school skema from Untis, and again after a change', async ({ page }) => {
  test.setTimeout(120_000)
  await signUpSchool(page, 'E2E Untis Skole', 'e2e-untis')
  const files = page.getByTestId('schedule-import-files')
  const read = page.getByTestId('schedule-import-read')
  const error = page.getByTestId('schedule-import-error')
  const changes = page.getByTestId('schedule-import-class-3A')

  // A file about students is stopped in the browser, and an unknown one leads to our help.
  await page.goto('/import?fane=skema')
  await files.setInputFiles(txt('GPU010.TXT', '"EH","Emma"'))
  await expect(error).toContainText('elever')
  await expect(read).toBeDisabled()
  await files.setInputFiles(NAMES)
  await expect(error).toContainText('Skema (GPU001.TXT) mangler')
  await files.setInputFiles(txt('skema.txt', 'Mandag;Dansk'))
  await read.click()
  await expect(page.getByTestId('schedule-import-help')).toHaveAttribute('href', /emne=flytning/)

  // Untis has no clock times, so the school's own must be there.
  await files.setInputFiles([txt('GPU001.TXT', MONDAY + TUESDAY), ...NAMES])
  await expect(page.getByTestId('schedule-import-missing')).toContainText('Klasse, Lokaler')
  await read.click()
  await expect(error).toContainText('Sæt skoledagen op')
  await api(page, 'PUT', '/time-slot-template', {
    lessonDurationMinutes: 45,
    dayStartTime: '08:00',
    dayEndTime: '12:30',
    activeDays: '1,2,3,4,5',
    breaks: [],
  })

  // Dansk is known. The klasse and the lærer need an answer.
  await read.click()
  const next = page.getByTestId('schedule-import-next')
  await expect(next).toBeDisabled()
  await page.getByTestId('schedule-import-Class-3A').selectOption('create')
  await page.getByTestId('schedule-import-Teacher-MHJ').selectOption('create')
  await next.click()
  await expect(changes).toContainText('2 nye')
  await page.getByTestId('schedule-import-apply').click()
  await expect(page.getByTestId('schedule-import-done')).toContainText('2 lektioner i 1 klasse')

  const [klasse] = await api<{ id: string }[]>(page, 'GET', '/classes')
  const [schema] = await api<{ id: string }[]>(page, 'GET', `/classes/${klasse.id}/schemas`)
  const lessons = await api<Lesson[]>(page, 'GET', `/classes/${klasse.id}/schemas/${schema.id}/slots`)
  const nextYear = new Date().getFullYear() + 1
  await api(page, 'PUT', `/classes/${klasse.id}/week-plan/slots?isoYear=${nextYear}&isoWeek=10`, {
    schemaSlotId: lessons.find((l) => l.weekday === 'Monday')!.id,
    description: 'Læs kapitel 3',
  })

  // Again without Monday's lektion: no questions this time, but a warning about its ugeplan.
  await page.goto('/import?fane=skema')
  await files.setInputFiles([txt('GPU001.TXT', TUESDAY), ...NAMES])
  await read.click()
  await expect(changes).toContainText('1 fjernet')
  await expect(page.getByTestId('schedule-import-lost')).toContainText('3A, mandag 08:00, Dansk')
  await page.getByTestId('schedule-import-apply').click()
  await page.getByTestId('schedule-import-confirm').click()
  await expect(page.getByTestId('schedule-import-done')).toContainText('1 lektion i 1 klasse')
})
