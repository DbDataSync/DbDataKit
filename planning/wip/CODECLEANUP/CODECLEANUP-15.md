# CODECLEANUP-15

Built: RemovedProducts, RemovedServer (Build, Sync), RemovedCommands (class, the console's, Runner's, Workspace's and Store's lists, PublishingGone
and ConsoleDeploys) and the web app's removedProducts are deleted; tests and docs updated; INSTALLER-19/-20 rows and INSTALLER's "What exists today"
updated for the voided messages. Not yet: builds and test runs.

Default: a Build, Sync or Store server still listed in a console's registry is relayed like any product with no route table (a person who opens it
gets "did not answer", since none of those programs has a server); the relay does not refuse it. Alternative: refuse every product the console does
not manage in the relay.
