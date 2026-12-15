# CTRHOST-15 work in progress

Built: `server id` in the shared pairing verbs (Gateway, Runner, Workspace, the console's identity home); ServiceJoins asks the console by
instance id and asks the service its id (`IdAsync`); ServiceHost keeps the ids in memory, verifies a service restarted with an unknown id once it
runs; unit tests; host doc and release notes. Not yet: the install test with service images that carry `server id`.

Default taken (CTRHOST-P49): the id comes from the service, kept in memory; an upgrade joins the services again.
