# CONNECTIONS-1 work in progress

Built: `Shared/web/console/src/connectionForms.ts` (a form per kind: sftp, scp, ftps, smb, s3, azure-blob, smtp; http, model-provider and
report-catalog stay text), the form above the YAML editor on the Connections page, a private key typed in a text area, vitest.

Not built yet: the Playwright story with testenv sftp, the CI step, docs, release note, planning row.

Choices: the form writes into the same YAML text (one file, one loader); secret references follow the sign-in method chosen.
