import { Route, Routes } from 'react-router-dom'
import { InvitePage, UsersPage } from '@dbdatakit/admin'
import { SignInScreen, useAuthStatus } from '@dbdatakit/shell'
import { BRAND } from './ConsoleShell'
import { ConnectionsPage } from './pages/ConnectionsPage'
import { DocsDirectoryPage, ModuleDocsPage } from './pages/DocsPages'
import { HomePage } from './pages/HomePage'
import { InstancesPage } from './pages/InstancesPage'
import { UpgradesPage } from './pages/UpgradesPage'
import { AddServerPage } from './pages/AddServerPage'
import { TrustPolicyPage } from './pages/TrustPolicyPage'
import { MonitoringPage } from './pages/MonitoringPage'
import { ApprovalsPage } from './pages/ApprovalsPage'
import { RunsPage } from './pages/RunsPage'
import { TrackingPage } from './pages/TrackingPage'
import { AuditPage } from './pages/AuditPage'
import { LogsPage } from './pages/LogsPage'
import { ConfigHistoryPage } from './pages/ConfigHistoryPage'
import { SecretsPage } from './pages/SecretsPage'
import { ServerModule } from './pages/ServerModule'
import { ServerStatePage } from './pages/ServerStatePage'
import { RestorePage } from './pages/RestorePage'
import { LineagePage } from './pages/LineagePage'
import { QualityPage } from './pages/QualityPage'
import { SetupPage } from './pages/SetupPage'
import { DeploymentsPage } from './pages/DeploymentsPage'
import { ReleasesPage } from './pages/ReleasesPage'
import { ViewsPage } from './pages/ViewsPage'
import { AgentsPage } from './pages/AgentsPage'
import { KnowledgePage } from './pages/KnowledgePage'
import { BacklogPage } from './pages/BacklogPage'
import { DeliveryPage } from './pages/DeliveryPage'
import { BindingsPage } from './pages/BindingsPage'
import { ChannelsPage } from './pages/ChannelsPage'

export default function App() {
  const { data: status, isLoading } = useAuthStatus()

  // Nothing is rendered until it is known whether anybody is signed in. Rendering the app first and
  // correcting to a sign-in screen would flash a shell full of failed requests.
  if (isLoading) return null

  // Redemption is reachable without a session — that is the entire point of an invitation, and
  // routing it behind the sign-in screen would be a door locked from the inside.
  if (window.location.pathname === '/invite') return <InvitePage product={BRAND} />

  if (status && !status.authenticated) return <SignInScreen product={BRAND} />

  return (
    <Routes>
      <Route path="/" element={<HomePage />} />
      <Route path="/instances" element={<InstancesPage />} />
      <Route path="/add-server" element={<AddServerPage />} />
      <Route path="/trust-policy" element={<TrustPolicyPage />} />
      <Route path="/upgrades" element={<UpgradesPage />} />
      <Route path="/state/:instance" element={<ServerStatePage />} />
      <Route path="/servers/:instance/*" element={<ServerModule />} />
      <Route path="/connections" element={<ConnectionsPage />} />
      <Route path="/docs" element={<DocsDirectoryPage />} />
      <Route path="/docs/:module/*" element={<ModuleDocsPage />} />
      <Route path="/lineage" element={<LineagePage />} />
      <Route path="/quality" element={<QualityPage />} />
      <Route path="/setup" element={<SetupPage />} />
      <Route path="/deployments" element={<DeploymentsPage />} />
      <Route path="/releases" element={<ReleasesPage />} />
      <Route path="/views" element={<ViewsPage />} />
      <Route path="/views/dashboards" element={<ViewsPage area="dashboards" />} />
      <Route path="/views/dashboards/:name" element={<ViewsPage area="dashboards" />} />
      <Route path="/views/catalog" element={<ViewsPage area="catalog" />} />
      <Route path="/views/reports" element={<ViewsPage area="reports" />} />
      <Route path="/views/reports/:name" element={<ViewsPage area="reports" />} />
      <Route path="/agents" element={<AgentsPage />} />
      <Route path="/knowledge" element={<KnowledgePage />} />
      <Route path="/backlog" element={<BacklogPage />} />
      <Route path="/delivery" element={<DeliveryPage />} />
      <Route path="/bindings" element={<BindingsPage />} />
      <Route path="/channels" element={<ChannelsPage />} />
      <Route path="/monitoring" element={<MonitoringPage />} />
      <Route path="/approvals" element={<ApprovalsPage />} />
      <Route path="/runs" element={<RunsPage />} />
      <Route path="/tracking" element={<TrackingPage />} />
      <Route path="/audit" element={<AuditPage />} />
      <Route path="/logs" element={<LogsPage />} />
      <Route path="/config-history" element={<ConfigHistoryPage />} />
      <Route path="/secrets" element={<SecretsPage />} />
      <Route path="/restore" element={<RestorePage />} />
      <Route path="/restore/bootstrap" element={<RestorePage area="bootstrap" />} />
      <Route path="/restore/configuration" element={<RestorePage area="configuration" />} />
      <Route path="/restore/configuration/:server" element={<RestorePage area="configuration" />} />
      <Route path="/restore/keys" element={<RestorePage area="keys" />} />
      <Route path="/restore/state" element={<RestorePage area="state" />} />
      <Route path="/restore/files" element={<RestorePage area="files" />} />
      <Route path="/users" element={<UsersPage />} />
      <Route path="*" element={<HomePage />} />
    </Routes>
  )
}
