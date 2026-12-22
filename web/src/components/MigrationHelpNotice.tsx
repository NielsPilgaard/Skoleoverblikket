import { SITE_URL } from '../constants/site'

/** Offers free migration help to a school coming from another system (task 56). Opens the public request form. */
export default function MigrationHelpNotice({ testId }: { testId: string }) {
  return (
    <p className="text-sm text-gray-600">
      Kommer I fra et andet system? Vi sætter jeres skema op gratis.{' '}
      <a
        href={`${SITE_URL}/book-demo?emne=flytning`}
        target="_blank"
        rel="noopener noreferrer"
        data-testid={testId}
        className="font-medium text-brand-700 underline hover:text-brand-800 whitespace-nowrap"
      >
        Få hjælp
      </a>
    </p>
  )
}
