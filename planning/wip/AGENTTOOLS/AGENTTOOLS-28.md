# AGENTTOOLS-28: group member-add and member-remove name the person

Built: `Operation.DetailInput` (input properties whose values go into an audit entry's details), checked by the catalog and carried in a
server's listing (`detail_input`); `group member-add|member-remove` name `user` as the target and `group` as a detail input.

Not yet: test runs.

Default: a new property `DetailInput` rather than reading the second target input. Example: Ana adds Bo to Analysts; the entry is
`group.member-add`, target Bo's id, detail `group 'g1'`.
