import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Field, useIsAdmin } from '@dbdatakit/shell'
import { consoleApi, type BackupSetChosen } from '../api'

const key = ['backup-set']

/** The form's values as a save sends them: an empty folder is none, and the numbers as typed (the console refuses what it does not take). */
export function chosenBackupSet(directory: string, everyHours: string, keep: string): BackupSetChosen {
  return { directory: directory.trim() || null, every_hours: Number(everyHours), keep: Number(keep) }
}

/**
 * The suite's backup set, on the Restore page's State tab: the folder servers run as programs write their snapshots into, how often each server
 * writes one and how many it keeps. An administrator saves it; the console copies it to every Gateway, Runner and Workspace with its configuration.
 * Under the host service each machine keeps its part in its own host folder, which the card names.
 *
 * Design: docs/backup-and-recovery.md#the-backup-set
 */
export function BackupSetCard() {
  const isAdmin = useIsAdmin()
  const client = useQueryClient()
  const shown = useQuery({ queryKey: key, queryFn: consoleApi.backupSet.get })
  const [directory, setDirectory] = useState('')
  const [every, setEvery] = useState('24')
  const [keep, setKeep] = useState('7')
  useEffect(() => {
    if (!shown.data) return
    setDirectory(shown.data.directory ?? '')
    setEvery(String(shown.data.every_hours))
    setKeep(String(shown.data.keep))
  }, [shown.data])
  const save = useMutation({
    mutationFn: () => consoleApi.backupSet.set(chosenBackupSet(directory, every, keep)),
    onSuccess: (saved) => { client.setQueryData(key, saved); void client.invalidateQueries({ queryKey: ['recovery'] }) },
  })

  return (
    <form className="card" style={{ marginBottom: 16 }} onSubmit={(e) => { e.preventDefault(); save.mutate() }} data-testid="backup-set">
      <h2 className="card-title">Backup set</h2>
      <div className="page-note">
        Each server writes a snapshot of its state and of the part of its volume a restore needs into its own subfolder of one set.
        {shown.data && <> Under the host service each machine keeps its part in <span className="mono" data-testid="backup-set-host-folder">{shown.data.host_folder}</span>, whatever the folder below says.</>}
      </div>
      {shown.data?.problem && <div className="banner error" role="alert" data-testid="backup-set-problem"><span className="mark">!</span><span>{shown.data.problem} Each server keeps the set it last received; saving replaces the file.</span></div>}
      <div className="row" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'flex-start', marginTop: 8 }}>
        <Field label="Folder for servers run as programs">
          <input className="input mono" style={{ minWidth: 320 }} value={directory} placeholder="/srv/dbdatakit-backups" disabled={!isAdmin} onChange={(e) => setDirectory(e.target.value)} data-testid="backup-set-directory" />
          <div className="hint">An absolute folder every such server reaches; empty for none.</div>
        </Field>
        <Field label="Every (hours)"><input className="input" type="number" min={0.01} step="any" value={every} disabled={!isAdmin} onChange={(e) => setEvery(e.target.value)} data-testid="backup-set-every" /></Field>
        <Field label="Snapshots kept"><input className="input" type="number" min={1} value={keep} disabled={!isAdmin} onChange={(e) => setKeep(e.target.value)} data-testid="backup-set-keep" /></Field>
      </div>
      <ErrorBanner error={shown.error ?? save.error} />
      {isAdmin
        ? <button type="submit" className="btn" disabled={save.isPending || !shown.data} data-testid="backup-set-save">Save</button>
        : <div className="hint" data-testid="backup-set-read-only">Only an administrator changes the backup set.</div>}
      {save.isSuccess && <span className="hint" data-testid="backup-set-saved">Saved. Each server takes it with its next copy of its configuration.</span>}
    </form>
  )
}
