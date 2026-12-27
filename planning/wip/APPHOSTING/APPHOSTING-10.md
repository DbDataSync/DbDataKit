# APPHOSTING-10 (work in progress)

## Built so far

- APPHOSTING-4 review fixes (docs, planning, the Host names wording), committed as APPHOSTING-4.

## Not built yet

- The store: one definition per instance name with `channel` and `previews` fields; previews follow the instance they preview.
- The host, the data gateway, the sessions, the identity home's roles for a preview.
- The management routes, the deploy of a preview, the console's deploy record, the Workspace's builds panel.
- The Gateway's instance editor (name, channel, previews), its ui-editors row, docs/apps.md and docs/publishing.md.

## Choices made

- Instances are kept in the definition store's default channel whatever channel they run; the channel is a field.
  Example: `billing-us` on `prod` and `billing-orders-fix` on `test` are both `app-instance/<name>` in one channel of the store.
- A preview pins the app version its deploy published, so two drafts previewing one instance do not replace each other's build.
- A Workspace preview goes to the `dev` channel unless the deploy names another (`ReleaseChannelNames.Dev`).

## Open questions

- none yet
