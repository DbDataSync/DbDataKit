# Testing dashboards and reports end to end

A script for a tester (plan 32 DBR11b): publish the retail model and its dashboard to a Gateway, open them from the console as two people whose access differs, resize, switch layout and edit. It needs a Gateway, a console it joined, the retail project's data on an engine the Gateway can read, and a Workspace server joined to the console, for the model.

What is real today and what is not: the **model** is published from a build project of the Workspace (it has the physical layer); the **dashboard** is published by the Gateway's own verb (`dbdatakit-gateway views publish`) or from the console's editor; the dashboard is read through the Gateway's `views` module. **Different access** today is the data source's home groups (a person outside them gets a `denied` entry in every widget that needs the data): row-level rules are plan 22's and are not built, so two people never see two row sets yet. The report is listed but not drawn (DBR14).

## 1. A Gateway with the module on

The walkthrough runs the Gateway from a checkout of this repository, so its commands below are the program's (`dbdatakit-gateway ... --repo <data
directory>`) and read files on the tester's machine. On a Gateway the host service runs, the same commands are `sudo dbdatakit gateway views ...`,
and a file they name is read inside the Gateway's container.

1. In the Gateway's `server.yaml` list the module:

   ```yaml
   modules: [flightsql, views]
   ```

   Start it. The module answers on the Gateway's public listener under `/-/views` (`public.listen` in `server.yaml`; 7820 below). The readiness component `views` is in the management listener's `/health/ready`. Through the console the module's status says it is on:
   `GET /relay/<gateway>/api/v1/views/status` gives `{"enabled": true, "state": "ok", ...}`.
2. Pair the console with the Gateway as usual. A person signs in to the console **through the identity home** (a person who is only the console's has no home groups, so every widget of theirs is refused).

## 2. Publish the model, then the dashboard

1. **The model.** In the Workspace, make a build project from the `retail` template, build it and publish it to the joined Gateway (the **Builds** tab, **Publish** with the Gateway as the target): its semantic model goes through the Gateway's shared publish route. Its data source is created read-only on the Gateway. Give the data source a **home group** in the project's connection file (`grants: { groups: [analysts] }`, `schema: connection/2`, and publish again; plan 22a GP03): only that group may read it.
2. **The dashboard**, from this repository:

   ```
   dbdatakit-gateway views publish --file DbDataBuild/templates/retail/dashboards/retail-sales-today.yaml --repo <data directory>
   dbdatakit-gateway views list --repo <data directory>
   ```

   The first prints `Published dashboard retail-sales-today version 1; it depends on semantic-model:retail_sales@<n>`. A model that is not published says `DBD-VIEW-060` and names it; a field the model lacks says `unknown_member` with the line and column; run it again after fixing and nothing was stored in between.
   The same document can be sent to a running Gateway with `PUT /relay/<gateway>/api/v1/dashboards/retail-sales-today` (`{"text": "<the file>"}`, the author role), which is what the console's editor does on **Save** for a published source.
3. The module serves it within the Gateway's poll (`DefinitionPollSeconds`, 5 seconds by default); every instance of a group does.

## 3. Open it as two people

1. Make two home users: **Ada** in the group the data source names, **Bob** in none (`identity` verbs, or the Identities screen). Sign in to the console as Ada.
2. **Views > Dashboards.** The **Source** says `<Gateway> (published)` and "every widget is read as you"; the row `retail-sales-today` is listed (there is no *Open file* here: a file is opened in the fixtures only). Open it: the board is drawn from the Gateway's rows (the numbers differ from the recorded fixtures).
   Switch the source to *Fixtures* and back (it is kept in the address as `?source=`); an address with an unknown `?source=` says so and shows what is available.
3. Sign out, sign in as Bob and open the same address: the page is drawn, and each widget that needs the data source shows an error tile with the Gateway's words ("Not authorized for data source ... it is for the home groups analysts"); the text widget still draws. Ada's page is not changed by Bob's visit (the cache is keyed by who asks).
4. Direct, with a token: `curl -k -H "Authorization: Bearer <personal access token>" https://<gateway>:7820/-/views/api/v1/dashboards/retail-sales-today` and `POST .../render` with `{"parameters": {}, "layout": "desk"}`. No token is a 401; a token of Bob's is the same 200 with error entries. Every call is in the audit (`view.open`, `view.render`: who, name@version, the parameter names).

## 4. Resize, switch layout, parameters

1. Resize the window (1920 x 1080, 1366 x 768, a phone width): the layout the window selects fills the page; nothing scrolls. `?layout=wall` (a fixed canvas, scaled) is honoured; **Layout** in the toolbar switches and keeps it in the address. Switching to a layout whose widgets were already resolved asks the Gateway for nothing more.
2. Choose a region in the **Region** control: the address gains `?p.region=West`, and only the widgets that use the parameter are asked of the Gateway again (the toolbar's "Last request" line names them). Reload: the same address is the same board.

## 5. Edit and publish a new version

1. **Edit** on the board. Change the title or move a tile, **Save**. On a published source, saving publishes a new version through the Gateway (the author role; a viewer's console gets a refusal in words). `dbdatakit-gateway views list --repo <data directory>` shows version 2; the board shows the change within the poll.
2. Open the editor in two browser tabs, save in one, save in the other: the second is a **conflict** (`expected_version` is stale) and offers a reload.
3. Break it: name an unknown measure (`sales.no_such_measure`) in a widget and Save: the editor shows the registry's refusal with the position, and version 2 is still what is served.
4. A report: **Reports**, **New report**. Add a text, two metrics and a table; place them (a row of two metrics with spans 6 and 6; the table in a second section that breaks before and repeats its head); set the page (Letter, landscape), a header with `{title}` and a footer with `Page {page} of {pages}`. Type `{nope}` in a header field: the loader refuses it at that field. The **Preview** below the form shows the draft with guides where pages start, before anything is saved; choosing a smaller page gives more guides. On the module's own listener `POST /api/v1/views/preview` with `{"kind": "report", "text": "<the draft>"}` and a token gives the rendered widgets of an unsaved draft as that person (a draft the registry would refuse is a 400 with the reason, and the install's audit has a `view.preview` row); the console's relay carries it (the Gateway's management API answers it in process, as the person the console names), so the editor on a Gateway source previews the same draft, and its text is also checked by the module as a publish would check it.

## 5a. Your own dashboards (plan 32 DBR12)

1. **Views > Dashboards**, **Source: My dashboards on `<Gateway>`**. The list is empty ("You have no dashboards of your own yet"). Open the published `retail-sales-today` (the other source) and use **Pin to my dashboard**: pick the *Net sales* widget, **A new dashboard...**, a name (`my-board`) and a title; **Pin**. Pin *Margin rate* into the same dashboard (it is then `my-board` in the list of targets): the dashboard has two widgets and version 2.
2. **My dashboards**: `my-board`, owner *You*, shared with *Only you*. Open it (the numbers are yours), **Edit** it (the editor of section 5, against your own store), change the title, **Save** (version 3). In a second tab save a change to the same dashboard, then Save in the first: a **conflict** that offers a reload.
3. **Share** `my-board` with *A group* `analysts` (a home group: it is the group the data source names) and with *A person* `bob` (his name in lower case). **History** lists every version; **Show** reads one, **Restore as a new version** brings it back (as version 5, say). **Promote to a file** shows `dashboards/my-board.yaml` and its text: copy it into a Build project's `dashboards/` folder, or an app's `views/`, and `dashboard validate` it.
4. Sign in as Ada (in `analysts`) in another browser: **My dashboards** lists `my-board` as **Shared with you** with its owner's name; open it: the board is drawn with **Ada's** rows, and there is no **Edit**; **Make my copy** makes her own. Sign in as Bob (a visitor): the dashboard is listed (shared to him by name) and every widget that needs the data source says why, in the data source's words. A person it is not shared with sees nothing and an address of it says "no dashboard ... that you may open".
5. **Pin a query result** (under the list): model `sales_catalog`, shape *A table*, the request `{"measures": ["orders.net_revenue"], "attributes": ["customers.region"], "limit": 100}`; **Pin** makes (or adds to) a dashboard of yours. A request with no `measures` is refused in words and nothing is saved.
6. Direct, with a token of the identity home: `curl -k -H "Authorization: Bearer <token>" https://<gateway>:7820/-/views/api/v1/my/views` and `PUT .../api/v1/my/dashboards/my-board` with `{"text": "<the document>"}`; `GET .../history`, `PUT .../shares` with `{"grantees": ["group:analysts"]}`. Every call is in the audit as `view.my.*`.

## 5b. Dashboards and reports as files of a Build project (plan 32 DBR29)

Needs a Workspace server joined to the console and a build project made from the `retail` template; the tab **Views** of a workspace of it (`BuildViewsPanel.tsx`).

1. **Open a workspace** of the project (the author role; without it the buttons are off and say so). The sample dashboard and report of the template are listed as `dashboards/retail-sales-today.yaml` and `reports/retail-sales-monthly.yaml`.
2. **New dashboard**: name it, give it a title, add a chart and a metric, place them, **Save**. The file `dashboards/<name>.yaml` is in the workspace (its files list it). The **Fields** of a widget list the measures and attributes of the project's own semantic model (read from the workspace, not from a Gateway); a project with no model says so and takes typed names.
3. Type a field the model does not have (`products.colour`) into a well, Save, go back and press **Check the project**: the finding names the file, the line and the engine's code (`unknown_member`). `dbdatabuild project compile --check` says the same. A report in `dashboards/` is `DBD-VIEW-001`.
4. Open the same file in two tabs, save in one, save in the other: a **conflict** naming the stored version (the file's hash), with a reload. Saving needs the author role of the project; a viewer's Save is off with the reason.
5. **Rows from**: choose a Gateway the console manages that runs the views module and the widget previews draw its rows through the console's relay (the preview of an unsaved draft, as you). With none chosen the preview says how to get rows; saving and publishing do not need them.
6. Commit and merge the workspace. Publishing a project's dashboards and reports to a Gateway from the Workspace is not built (plan 33 SC20n): publish the merged file with `dbdatakit-gateway views publish --file <the file> --repo <data directory>`, after the model (step 2). `dbdatakit-gateway views list --repo <data directory>` shows it.

## 6. Get a PDF (plan 32 DBR15)

Export is off until the host is told which browser to use.
1. Get the pieces once, from the repository root: `scripts/fetch-chromium.sh` (the pinned Chrome for Testing, about 200 MB, under `.chromium/linux-x64/`), `scripts/fetch-fonts.sh` (the bundled Noto fonts, 1.5 MB, under `.fonts/`), and the print page: `cd Shared/web && npm ci --workspace @dbdatakit/visuals --include-workspace-root && npm run build:print -w @dbdatakit/visuals` (writes `visuals/dist/print/print.js` and `print.css`).
2. In the Gateway's `server.yaml` (the `views` module is on, as in section 1) add
   ```yaml
   views:
     export:
       mode: pinned                      # or: system, with path: /usr/bin/google-chrome (an installed Chrome or Edge; its version is recorded)
       pageAssets: /path/to/Shared/web/visuals/dist/print
       # noSandbox: true                 # only as root or in a container
   ```
   (`--Gateway:Views:Export:Mode=pinned --Gateway:Views:Export:PageAssets=...` on the command line.) Restart. `curl -k https://<gateway>:7820/-/views/health` says `export: {available: true, browser: "HeadlessChrome/156...."}`; if not, `reason` says which setting or file.
3. Take the PDF with a token of the identity home: `curl -k -H "Authorization: Bearer <token>" -o sales.pdf "https://<gateway>:7820/-/views/api/v1/dashboards/retail-sales-today/export?format=pdf"`; `?layout=print` or `?layout=wall` names a layout, `&p.region=West` sets a parameter. A report: `/-/views/api/v1/reports/<name>/export`. Open it: one page for a dashboard (A4 landscape, or the canvas's own size), the report's pages with its header and footer ("Page n of N").
4. A person whose groups lack the data source gets a PDF with an error where the rows would be (the same as the screen). `GET .../print` is the same page as HTML for the browser's own Print. Every download is in the audit (`view.export`, with the pages and the browser version).
5. Break it: a wrong `path` or a pin of another version (`export unavailable: ...` in the health and a 501 naming `views.export.path`), no `pageAssets`, `fonts.required: [No Such Font]` (unavailable, naming the font).

## What a tester may not find (known gaps)

* Rows that differ by person: plan 22. Today only the data source's groups differ.
* An app's narrowed token over REST, and a dashboard inside an app (the apps host does not call the module yet).
* A PDF comes only from the module's own listener (a curl or an app with a token), not from the console: the relay carries JSON, so the console's Print preview stays disabled; use the browser's Print on the report, or `.../print` on the module. No CSV, xlsx or SVG (DBR17), no scheduled delivery (DBR18), no way to remove a published document.
* Images in a dashboard (files in the version): the Gateway's publish takes the document only, so a dashboard with an `image` widget is refused (`DBD-VIEW-063`).
