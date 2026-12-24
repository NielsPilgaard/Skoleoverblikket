import { SITE_URL } from '../constants/site'

/** Offers free migration help to a school coming from another system (tasks 56 and 101). Links to the public guide and the request form. */
export default function MigrationHelpNotice({ testId }: { testId: string }) {
  return (
    <p className="text-sm text-gray-600">
      Kommer I fra et andet system? Send os jeres nuværende skema, så sætter vi det op gratis.{' '}
      <a
        href={`${SITE_URL}/skift-system`}
        target="_blank"
        rel="noopener noreferrer"
        data-testid="migration-guide-link"
        className="font-medium text-brand-700 underline hover:text-brand-800 whitespace-nowrap"
      >
        Se hvordan
      </a>{' '}
      eller{' '}
      <a
        href={`${SITE_URL}/book-demo?emne=flytning`}
        target="_blank"
        rel="noopener noreferrer"
        data-testid={testId}
        className="font-medium text-brand-700 underline hover:text-brand-800 whitespace-nowrap"
      >
        få hjælp
      </a>
    </p>
  )
}
