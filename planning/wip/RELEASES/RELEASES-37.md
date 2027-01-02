# RELEASES-37 (work in progress)

Built so far: nothing yet.

Plan:
- The definitions module's tables that named a channel (serving, event, instance status, activation hold, staged hold) key by deployment;
  two new tables: each channel's stable id with its name as the label, and each deployment's lifecycle and channel id.
- The channel routes of today go to the channel's implicit deployment.
- A database at the old layout: the new migration drops the channel-keyed tables, and the service says which module and to publish again.
- The Channels page's list of what is left under a channel off the list names the lifecycle.

Open: how a rename reaches each group from the console (the row's "rename changes the name in the console's own files").
