# RELEASES-37: channel renames disabled

Built so far: the console refuses a save of the channels list that leaves out a channel and adds another (code `rename`), with the steps; the Channels page fixes the name of a saved channel and says why such a save cannot be made; `DefinitionDeployments.RenameChannel` and its test are gone.

Left: docs (publishing.md, RELEASES.md design and L2, CHANNELS.md), release note, the row, build and tests.

Choices:
- Any save that both leaves out a channel and adds one is refused, whatever the counts. Example: a new install's list `prod, test, dev` saved as `live-eu, live-us, prod` is refused; the administrator adds `live-eu` and `live-us` in one save and leaves out `test` and `dev` in the next.
