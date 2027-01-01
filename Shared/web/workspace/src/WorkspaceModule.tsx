import { Route, Routes } from 'react-router-dom'
import { Navigate } from '@dbdatakit/shell'
import { WorkspacePage } from './pages/WorkspacePage'
import { WorkspacesPage } from './pages/WorkspacesPage'
import { DraftPage } from './pages/DraftPage'

/** The Workspace server's screens as a module of a host: the projects it hosts, the workspaces people author them in, a draft across its workspace's projects (`/:workspace/:draft`: its changes, one commit and one merge for all of them), one project of a draft in its two areas (Files, and the Designer a host registered for its kind with `registerDesigner`: `/:workspace/:project/:draft/files/...`, `/:workspace/:project/:draft/designer/...`) with its builds. */
export function WorkspaceModule() {
  return (
    <Routes>
      <Route path="/" element={<WorkspacesPage />} />
      <Route path="/:workspace/:id" element={<DraftPage />} />
      <Route path="/:workspace/:project/:id/*" element={<WorkspacePage />} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  )
}
