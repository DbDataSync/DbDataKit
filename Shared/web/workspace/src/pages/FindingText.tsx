import { diagnosticDocs } from '../model'

/**
 * A finding's code; a code of Build's (`DDB-104`) is a link to its section of the console's page of diagnostic codes. The link opens a new tab, so the draft, the editor and the check's
 * findings stay where they were. A plain address, not the router's link: the page is the console's, outside the module's own routes, and a static rendering needs no router.
 */
export function DiagnosticCode({ code }: { code: string }) {
  const docs = diagnosticDocs(code)
  return docs
    ? <a href={docs} target="_blank" rel="noreferrer noopener" data-testid="wsp-diagnostic-docs" data-code={code} title={`What ${code} means and how to fix it`}>{code}</a>
    : <>{code}</>
}

/** A finding as one line, as `checkLine` writes it (`models/marts/orders.yml:29 DDB-101: the reason`), with its code a link when Build's docs explain it. */
export function FindingText({ finding }: { finding: { code: string; message: string; file: string | null; line: number | null } }) {
  const place = finding.file ? `${finding.file}${finding.line ? `:${finding.line}` : ''} ` : ''
  return <>{place}<DiagnosticCode code={finding.code} />: {finding.message}</>
}
