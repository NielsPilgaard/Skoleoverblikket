import { SITE_URL } from '../constants/site'

const linkProps = {
  target: '_blank',
  rel: 'noopener noreferrer',
  className: 'text-brand-600 hover:underline',
}

/** "handelsbetingelserne og databehandleraftalen", each a link to its page on the public site. */
export default function AgreementLinks() {
  return (
    <>
      <a href={`${SITE_URL}/handelsbetingelser`} data-testid="terms-link" {...linkProps}>
        handelsbetingelserne
      </a>{' '}
      og{' '}
      <a href={`${SITE_URL}/databehandleraftale`} data-testid="signup-dpa-link" {...linkProps}>
        databehandleraftalen
      </a>
    </>
  )
}
