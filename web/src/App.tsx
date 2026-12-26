import './App.css'
import { lazy, type ReactElement, Suspense } from 'react'
import { BrowserRouter, Routes, Route, Navigate, Outlet } from 'react-router-dom'
import { HelmetProvider } from 'react-helmet-async'
import ScrollToTop from './components/ScrollToTop'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { AuthProvider } from './auth/AuthProvider'
import { useAuth } from './auth/useAuth'
import Layout from './components/Layout'
import ViewModeToolbar from './components/ViewModeToolbar'
import OutageNotice from './components/OutageNotice'

// Keep critical public pages as regular imports
import LoginPage from './pages/LoginPage'
import SignupPage from './pages/SignupPage'
import InvitationAcceptPage from './pages/InvitationAcceptPage'

// Lazy load all other pages
const DashboardPage = lazy(() => import('./pages/DashboardPage'))
const MySchedulePage = lazy(() => import('./pages/MySchedulePage'))
const StaffDashboardPage = lazy(() => import('./pages/StaffDashboardPage'))
const ClassesPage = lazy(() => import('./pages/ClassesPage'))
const SchemaBuilderPage = lazy(() => import('./pages/SchemaBuilderPage'))
const StaffPage = lazy(() => import('./pages/StaffPage'))
const StaffSchedulePage = lazy(() => import('./pages/StaffSchedulePage'))
const CoursesPage = lazy(() => import('./pages/CoursesPage'))
const RoomsPage = lazy(() => import('./pages/RoomsPage'))
const RoomSchedulePage = lazy(() => import('./pages/RoomSchedulePage'))
const PrintSchemaPage = lazy(() => import('./pages/PrintSchemaPage'))
const SfoPrintPage = lazy(() => import('./pages/SfoPrintPage'))
const WeekPlanPrintPage = lazy(() => import('./pages/WeekPlanPrintPage'))
const SchoolSettingsPage = lazy(() => import('./pages/SchoolSettingsPage'))
const SchoolSetupWizardPage = lazy(() => import('./pages/SchoolSetupWizardPage'))
const FilesPage = lazy(() => import('./pages/FilesPage'))
const BillingPage = lazy(() => import('./pages/BillingPage'))
const ExportsPage = lazy(() => import('./pages/ExportsPage'))
const ClassTimeSlotsPage = lazy(() => import('./pages/ClassTimeSlotsPage'))
const CalendarPage = lazy(() => import('./pages/CalendarPage'))
const WeekPlanPage = lazy(() => import('./pages/WeekPlanPage'))
const SfoPage = lazy(() => import('./pages/SfoPage'))
const StudentsPage = lazy(() => import('./pages/StudentsPage'))
const StudentPage = lazy(() => import('./pages/StudentPage'))
const ParentsPage = lazy(() => import('./pages/ParentsPage'))
const BoardMembersPage = lazy(() => import('./pages/BoardMembersPage'))
const YearRollPage = lazy(() => import('./pages/ClassRolloverPage'))
const ParentSchemaPage = lazy(() => import('./pages/parent/ParentSchemaPage'))
const ParentCalendarPage = lazy(() => import('./pages/parent/ParentCalendarPage'))
const ParentWeekPlanPage = lazy(() => import('./pages/parent/ParentWeekPlanPage'))
const ParentProfilePage = lazy(() => import('./pages/parent/ParentProfilePage'))
const AccountPage = lazy(() => import('./pages/AccountPage'))
const HelpArticlePage = lazy(() => import('./pages/HelpArticlePage'))
const BackofficeLayout = lazy(() => import('./pages/backoffice/BackofficeLayout'))
const BackofficeTenantsPage = lazy(() => import('./pages/backoffice/BackofficeTenantsPage'))
const BackofficeTenantDetailPage = lazy(
  () => import('./pages/backoffice/BackofficeTenantDetailPage')
)
const BackofficeEmailPreviewPage = lazy(
  () => import('./pages/backoffice/BackofficeEmailPreviewPage')
)
const BackofficeSubProcessorNoticePage = lazy(
  () => import('./pages/backoffice/BackofficeSubProcessorNoticePage')
)
const ParentDirectoryPage = lazy(() => import('./pages/ParentDirectoryPage'))
const ParentAbsencePage = lazy(() => import('./pages/parent/ParentAbsencePage'))
const AbsencePage = lazy(() => import('./pages/AbsencePage'))
const AttendancePage = lazy(() => import('./pages/AttendancePage'))
const StaffAbsencePage = lazy(() => import('./pages/StaffAbsencePage'))
const SubstituteCoverPage = lazy(() => import('./pages/SubstituteCoverPage'))
const SubstituteCoverDetailPage = lazy(() => import('./pages/SubstituteCoverDetailPage'))
const NotificationPreferencesPage = lazy(() => import('./pages/NotificationPreferencesPage'))
const ClassChatPage = lazy(() => import('./pages/ClassChatPage'))
const ContactBookPage = lazy(() => import('./pages/ContactBookPage'))
const ParentContactBookPage = lazy(() => import('./pages/parent/ParentContactBookPage'))
const MessagesPage = lazy(() => import('./pages/MessagesPage'))
const VacationRegistrationPage = lazy(() => import('./pages/VacationRegistrationPage'))
const VacationRegistrationDetailPage = lazy(() => import('./pages/VacationRegistrationDetailPage'))
const ParentVacationRegistrationPage = lazy(
  () => import('./pages/parent/ParentVacationRegistrationPage')
)
const BoardDashboardPage = lazy(() => import('./pages/BoardDashboardPage'))
const BoardFilesPage = lazy(() => import('./pages/BoardFilesPage'))
const BoardSchemasPage = lazy(() => import('./pages/BoardSchemasPage'))
const BoardStaffPage = lazy(() => import('./pages/BoardStaffPage'))
const ComplianceCoveragePage = lazy(() => import('./pages/ComplianceCoveragePage'))
const BoardInvitationPage = lazy(() => import('./pages/BoardInvitationPage'))
const ImportPage = lazy(() => import('./pages/ImportPage'))
const LinksPage = lazy(() => import('./pages/LinksPage'))
const PartnerLayout = lazy(() => import('./components/PartnerLayout'))
const PartnerInvitePage = lazy(() => import('./pages/PartnerInvitePage'))
const PartnerQrPage = lazy(() => import('./pages/PartnerQrPage'))
const PartnerSchoolsPage = lazy(() => import('./pages/PartnerSchoolsPage'))
const PartnerInvitationPage = lazy(() => import('./pages/PartnerInvitationPage'))
const BackofficePartnersPage = lazy(() => import('./pages/backoffice/BackofficePartnersPage'))

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 1,
      staleTime: 10_000,
    },
  },
})

/**
 * Renders nothing until Keycloak init settles, then the matched route inside a Suspense boundary
 * for the lazy pages.
 */
function AuthReady() {
  const { initialized } = useAuth()
  if (!initialized) return null
  return (
    <Suspense
      fallback={<div className="flex items-center justify-center min-h-screen">Indlæser...</div>}
    >
      <Outlet />
    </Suspense>
  )
}

function HomeRedirect() {
  const { authenticated, isAdmin, isParent, isBoard, isSuperAdmin, isPartner, viewAs } = useAuth()
  if (authenticated) {
    if (isSuperAdmin && viewAs === 'default') return <Navigate to="/backoffice" replace />
    if (isPartner) return <Navigate to="/partner" replace />
    if (isParent) return <Navigate to="/foraeldrevisning/skema" replace />
    if (isBoard) return <Navigate to="/bestyrelse/oversigt" replace />
    return <Navigate to={isAdmin ? '/dashboard' : '/mig/oversigt'} replace />
  }
  // The front page is the marketing site (site/), on its own domain.
  return <Navigate to="/login" replace />
}

function AdminRoute({ children }: { children: ReactElement }) {
  const { isAdmin } = useAuth()
  if (!isAdmin) return <Navigate to="/mig/oversigt" replace />
  return <>{children}</>
}

function ParentRoute({ children }: { children: ReactElement }) {
  const { isParent } = useAuth()
  // Route through HomeRedirect — the caller may be staff or admin, and each
  // resolves to a different landing page.
  if (!isParent) return <Navigate to="/" replace />
  return <>{children}</>
}

function SuperAdminRoute({ children }: { children: ReactElement }) {
  const { isSuperAdmin } = useAuth()
  if (!isSuperAdmin) return <Navigate to="/dashboard" replace />
  return <>{children}</>
}

function PartnerRoute({ children }: { children: ReactElement }) {
  const { isPartner } = useAuth()
  if (!isPartner) return <Navigate to="/" replace />
  return <>{children}</>
}

function BoardRoute({ children }: { children: ReactElement }) {
  const { isBoard } = useAuth()
  // Route through HomeRedirect — see ParentRoute.
  if (!isBoard) return <Navigate to="/" replace />
  return <>{children}</>
}

/** Staff and admins (anyone acting as staff); parents and board members land elsewhere. */
function SchoolStaffRoute({ children }: { children: ReactElement }) {
  const { isParent, isBoard, actingAs } = useAuth()
  if (isParent || isBoard || actingAs !== 'staff') {
    return <Navigate to="/" replace />
  }
  return <>{children}</>
}

/** Staff-only (Teacher/Aide/Vikar) — admins, parents, board members and default-mode super admins land elsewhere. */
function StaffRoute({ children }: { children: ReactElement }) {
  const { isAdmin, isParent, isBoard, isSuperAdmin, viewAs } = useAuth()
  if (isAdmin || isParent || isBoard || (isSuperAdmin && viewAs === 'default')) {
    return <Navigate to="/" replace />
  }
  return <>{children}</>
}

export default function App() {
  return (
    <HelmetProvider>
      <BrowserRouter>
        <AuthProvider>
          <QueryClientProvider client={queryClient}>
            <ScrollToTop />
            <ViewModeToolbar />
            <OutageNotice />
            <Routes>
              <Route element={<AuthReady />}>
                <Route path="/" element={<HomeRedirect />} />
                {/* Public routes */}
                <Route path="login" element={<LoginPage />} />
                <Route path="signup" element={<SignupPage />} />
                <Route path="invitation/:token" element={<InvitationAcceptPage />} />
                <Route path="parent-invitation/:token" element={<InvitationAcceptPage />} />
                <Route path="board-invitation/:token" element={<BoardInvitationPage />} />
                <Route path="partner-invitation/:token" element={<PartnerInvitationPage />} />
                <Route path="udskriv/klasse/:classId" element={<PrintSchemaPage />} />
                <Route path="udskriv/medarbejder/:staffId" element={<PrintSchemaPage />} />
                <Route path="udskriv/lokale/:roomId" element={<PrintSchemaPage />} />
                <Route path="udskriv/sfo" element={<SfoPrintPage />} />
                <Route path="udskriv/ugeplan" element={<WeekPlanPrintPage />} />

                {/* Pages outside Layout (no sidebar) */}
                <Route path="setup" element={<SchoolSetupWizardPage />} />
                <Route
                  path="partner"
                  element={
                    <PartnerRoute>
                      <PartnerLayout />
                    </PartnerRoute>
                  }
                >
                  <Route index element={<PartnerInvitePage />} />
                  <Route path="inviter/:days" element={<PartnerQrPage />} />
                  <Route path="skoler" element={<PartnerSchoolsPage />} />
                </Route>
                <Route
                  path="backoffice"
                  element={
                    <SuperAdminRoute>
                      <BackofficeLayout />
                    </SuperAdminRoute>
                  }
                >
                  <Route index element={<Navigate to="tenants" replace />} />
                  <Route path="tenants" element={<BackofficeTenantsPage />} />
                  <Route path="tenants/:schoolId" element={<BackofficeTenantDetailPage />} />
                  <Route path="partnere" element={<BackofficePartnersPage />} />
                  <Route path="emails" element={<BackofficeEmailPreviewPage />} />
                  <Route
                    path="underdatabehandlere"
                    element={<BackofficeSubProcessorNoticePage />}
                  />
                </Route>

                {/* Authenticated app */}
                <Route path="/" element={<Layout />}>
                  <Route
                    path="dashboard"
                    element={
                      <AdminRoute>
                        <DashboardPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="mig/oversigt"
                    element={
                      <StaffRoute>
                        <StaffDashboardPage />
                      </StaffRoute>
                    }
                  />
                  <Route path="mig/skema" element={<MySchedulePage />} />
                  <Route
                    path="mig/fravaer"
                    element={
                      <StaffRoute>
                        <StaffAbsencePage />
                      </StaffRoute>
                    }
                  />
                  <Route
                    path="vikardaekning"
                    element={
                      <AdminRoute>
                        <SubstituteCoverPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="vikardaekning/:id"
                    element={
                      <AdminRoute>
                        <SubstituteCoverDetailPage />
                      </AdminRoute>
                    }
                  />
                  <Route path="klasser" element={<ClassesPage />} />
                  <Route path="klasser/:classId/skema/:schemaId" element={<SchemaBuilderPage />} />
                  <Route
                    path="klasser/:classId/lektioner"
                    element={
                      <AdminRoute>
                        <ClassTimeSlotsPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="klasser/:classId/schemas/:schemaId/lektioner"
                    element={<ClassTimeSlotsPage />}
                  />
                  <Route
                    path="medarbejdere"
                    element={
                      <AdminRoute>
                        <StaffPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="medarbejdere/:staffId/skema"
                    element={
                      <AdminRoute>
                        <StaffSchedulePage />
                      </AdminRoute>
                    }
                  />
                  <Route path="fag" element={<CoursesPage />} />
                  <Route path="lokaler" element={<RoomsPage />} />
                  <Route path="lokaler/:roomId/skema" element={<RoomSchedulePage />} />
                  <Route path="filer" element={<FilesPage />} />
                  <Route
                    path="eksporter"
                    element={
                      <AdminRoute>
                        <ExportsPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="abonnement"
                    element={
                      <AdminRoute>
                        <BillingPage />
                      </AdminRoute>
                    }
                  />
                  <Route path="kalender" element={<CalendarPage />} />
                  <Route path="links" element={<LinksPage />} />
                  <Route path="klasser/:classId/ugeplan" element={<WeekPlanPage />} />
                  <Route
                    path="indstillinger"
                    element={
                      <AdminRoute>
                        <SchoolSettingsPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="sfo"
                    element={
                      <AdminRoute>
                        <SfoPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="elever"
                    element={
                      <AdminRoute>
                        <StudentsPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="elever/:studentId"
                    element={
                      <SchoolStaffRoute>
                        <StudentPage />
                      </SchoolStaffRoute>
                    }
                  />
                  <Route
                    path="foraeldre"
                    element={
                      <AdminRoute>
                        <ParentsPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="bestyrelsesmedlemmer"
                    element={
                      <AdminRoute>
                        <BoardMembersPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="aarsrul"
                    element={
                      <AdminRoute>
                        <YearRollPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/skema"
                    element={
                      <ParentRoute>
                        <ParentSchemaPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/kalender"
                    element={
                      <ParentRoute>
                        <ParentCalendarPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/ugeplan"
                    element={
                      <ParentRoute>
                        <ParentWeekPlanPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/kontakt"
                    element={
                      <ParentRoute>
                        <ParentDirectoryPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/fravaer"
                    element={
                      <ParentRoute>
                        <ParentAbsencePage />
                      </ParentRoute>
                    }
                  />
                  <Route path="fravaer" element={<AbsencePage />} />
                  <Route path="fravaer/fremmoede/:classId" element={<AttendancePage />} />
                  <Route path="klassechat" element={<ClassChatPage />} />
                  <Route path="kontaktbog" element={<ContactBookPage />} />
                  <Route
                    path="foraeldrevisning/kontaktbog"
                    element={
                      <ParentRoute>
                        <ParentContactBookPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/profil"
                    element={
                      <ParentRoute>
                        <ParentProfilePage />
                      </ParentRoute>
                    }
                  />
                  <Route path="min-konto" element={<AccountPage />} />
                  <Route path="hjaelp/:slug" element={<HelpArticlePage />} />
                  <Route
                    path="indstillinger/notifikationer"
                    element={<NotificationPreferencesPage />}
                  />
                  <Route path="beskeder" element={<MessagesPage />} />
                  <Route
                    path="ferieindmelding"
                    element={
                      <AdminRoute>
                        <VacationRegistrationPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="ferieindmelding/:id"
                    element={
                      <AdminRoute>
                        <VacationRegistrationDetailPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/links"
                    element={
                      <ParentRoute>
                        <LinksPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="foraeldrevisning/ferieindmelding"
                    element={
                      <ParentRoute>
                        <ParentVacationRegistrationPage />
                      </ParentRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/oversigt"
                    element={
                      <BoardRoute>
                        <BoardDashboardPage />
                      </BoardRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/filer"
                    element={
                      <BoardRoute>
                        <BoardFilesPage />
                      </BoardRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/skemaer"
                    element={
                      <BoardRoute>
                        <BoardSchemasPage />
                      </BoardRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/links"
                    element={
                      <BoardRoute>
                        <LinksPage />
                      </BoardRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/medarbejdere"
                    element={
                      <BoardRoute>
                        <BoardStaffPage />
                      </BoardRoute>
                    }
                  />
                  <Route
                    path="staa-maal-med"
                    element={
                      <AdminRoute>
                        <ComplianceCoveragePage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="import"
                    element={
                      <AdminRoute>
                        <ImportPage />
                      </AdminRoute>
                    }
                  />
                  <Route
                    path="bestyrelse/staa-maal-med"
                    element={
                      <BoardRoute>
                        <ComplianceCoveragePage />
                      </BoardRoute>
                    }
                  />
                </Route>
              </Route>
            </Routes>
          </QueryClientProvider>
        </AuthProvider>
      </BrowserRouter>
    </HelmetProvider>
  )
}
