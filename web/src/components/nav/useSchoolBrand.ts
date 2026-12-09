import { useQuery } from '@tanstack/react-query'
import { getApiV1SchoolsSettingsOptions } from '../../api/generated/@tanstack/react-query.gen'
import { useAuth } from '../../auth/useAuth'

/** The school's logo and name, linking to the role's start page. */
export function useSchoolBrand() {
  const { isAdmin, isParent, isBoard } = useAuth()
  const { data: school } = useQuery({
    ...getApiV1SchoolsSettingsOptions(),
    enabled: isAdmin,
  })
  const home = isAdmin
    ? '/dashboard'
    : isParent
      ? '/foraeldrevisning/skema'
      : isBoard
        ? '/bestyrelse/oversigt'
        : '/mig/oversigt'
  return { logoUrl: school?.logoUrl, name: school?.name, home }
}
