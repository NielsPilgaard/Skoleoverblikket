import { useQuery } from '@tanstack/react-query'
import { Link, useParams } from 'react-router-dom'
import { getApiV1StudentsByIdOptions } from '../api/generated/@tanstack/react-query.gen'
import type { StudentParentContactDto } from '../api/generated/types.gen'
import { useAuth } from '../auth/useAuth'
import { MailIcon, PhoneIcon } from '../components/ui/icons'
import { usePageTitle } from '../hooks/usePageTitle'
import { useSubscription } from '../hooks/useSubscription'

function initials(name: string) {
  const parts = name.trim().split(/\s+/)
  return (
    (parts[0]?.[0] ?? '') + (parts.length > 1 ? parts[parts.length - 1][0] : '')
  ).toUpperCase()
}

function Avatar({ name, url }: { name: string; url?: string | null }) {
  if (url) return <img src={url} alt="" className="size-14 rounded-full object-cover" />
  return (
    <span className="size-14 rounded-full bg-brand-100 text-brand-800 flex items-center justify-center text-lg font-semibold">
      {initials(name)}
    </span>
  )
}

function ParentCard({ parent }: { parent: StudentParentContactDto }) {
  const line = 'flex items-center gap-2 min-h-11'
  const icon = 'w-4 h-4 shrink-0 text-gray-500'
  const address = [parent.address, [parent.postalCode, parent.city].filter(Boolean).join(' ')]
    .filter(Boolean)
    .join(', ')
  return (
    <li
      data-testid="student-parent"
      className="rounded-xl border border-gray-200 bg-white px-4 py-3"
    >
      <p className="font-semibold text-gray-900">{parent.name}</p>
      {parent.adresseBeskyttet ? (
        <p data-testid="student-parent-protected" className="mt-1 text-sm text-gray-600">
          Adressebeskyttet: telefon, e-mail og adresse vises ikke.
        </p>
      ) : (
        <div className="mt-1 text-[15px]">
          {parent.phone && (
            <a href={`tel:${parent.phone}`} className={`${line} text-brand-700 hover:underline`}>
              <PhoneIcon className={icon} />
              {parent.phone}
            </a>
          )}
          {parent.email && (
            <a href={`mailto:${parent.email}`} className={`${line} text-brand-700 hover:underline`}>
              <MailIcon className={icon} />
              <span className="min-w-0 break-all">{parent.email}</span>
            </a>
          )}
          {address && <p className="min-h-11 flex items-center pl-6 text-gray-700">{address}</p>}
        </div>
      )}
    </li>
  )
}

/** An elev's contact card: class, SFO and how to reach the parents. Admins and the elev's teachers. */
export default function StudentPage() {
  const { studentId = '' } = useParams()
  const { isAdmin } = useAuth()
  const { hasParentModule } = useSubscription()
  const {
    data: student,
    isLoading,
    isError,
  } = useQuery(getApiV1StudentsByIdOptions({ path: { id: studentId } }))
  usePageTitle(student?.name ?? 'Elev')

  if (isLoading) return <p className="px-4 py-8 text-sm text-gray-400">Indlæser…</p>
  if (isError || !student) {
    return (
      <div className="px-4 py-8 space-y-2">
        <p className="text-sm text-gray-700">
          Eleven findes ikke, eller du har ikke adgang til elevens klasse.
        </p>
        {isAdmin && (
          <Link to="/elever" className="text-sm text-brand-700 underline">
            Til elevlisten
          </Link>
        )}
      </div>
    )
  }

  const parents = student.parents ?? []
  const classLink = student.classSchemaId
    ? `/klasser/${student.classId}/skema/${student.classSchemaId}`
    : '/klasser'

  return (
    <div data-testid="student-page" className="max-w-2xl mx-auto px-4 py-6 sm:py-8 space-y-6">
      {isAdmin && (
        <Link to="/elever" className="text-sm text-gray-500 hover:text-gray-800">
          ← Elever
        </Link>
      )}
      <header className="flex items-center gap-4">
        <Avatar name={student.name} url={student.avatarUrl} />
        <div className="min-w-0">
          <h1
            data-testid="student-name"
            className="font-display text-2xl font-semibold text-gray-900 break-words"
          >
            {student.name}
          </h1>
          <p className="text-sm text-gray-600">
            <Link
              to={classLink}
              data-testid="student-class"
              className="text-brand-700 hover:underline"
            >
              {student.className}
            </Link>
            {' · '}
            {student.isEnrolledInSfo ? 'Går i SFO' : 'Ikke i SFO'}
          </p>
        </div>
      </header>

      <section aria-labelledby="student-parents" className="space-y-2">
        <h2 id="student-parents" className="text-sm font-semibold text-gray-700">
          Forældre
        </h2>
        {parents.length === 0 ? (
          <p className="text-sm text-gray-500">Ingen forældre er tilknyttet eleven.</p>
        ) : (
          <ul className="space-y-2">
            {parents.map((p) => (
              <ParentCard key={p.id} parent={p} />
            ))}
          </ul>
        )}
      </section>

      {hasParentModule && parents.length > 0 && (
        <div className="flex flex-wrap gap-2">
          <Link
            to="/beskeder"
            className="inline-flex items-center min-h-11 px-4 rounded-lg bg-brand-600 text-white text-sm font-medium hover:bg-brand-700"
          >
            Skriv en besked
          </Link>
          <Link
            to="/kontaktbog"
            className="inline-flex items-center min-h-11 px-4 rounded-lg border border-gray-300 text-sm font-medium text-gray-800 hover:bg-gray-50"
          >
            Åbn kontaktbogen
          </Link>
        </div>
      )}
    </div>
  )
}
