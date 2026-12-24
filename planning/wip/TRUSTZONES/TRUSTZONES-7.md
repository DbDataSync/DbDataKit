# TRUSTZONES-7 and TRUSTZONES-11 (one branch, one pull request)

## Built so far

- -7: the Runner already tells the Gateways its runner.yaml lists (`RunnerDataChanges`, `GatewayLinkList`); the code pairing is gone. Left: the
  "Done when" tests (servers suite: a run on the Runner clears the linked Gateway's cache for the dataset; `gateway add` is not a command).
- -11: instances.yaml keeps each instance's address (`addresses:`); a further instance's join adds its address; the console's calls to a group go to
  the instance that answered last and fail over to the others on a connection failure; `server list` lists each instance; `server forget-instance`;
  a host's token request names the service's address, so an instance listed elsewhere (another machine, a moved one) gets a token.

## Not built yet

- Servers page group node with instances; Playwright story; docs/install.md section; tests.

## Choices

- A call addressed to one instance's own address goes there only (the group key handover names an instance); only a call to the group's registered
  address fails over. Example: the console reads runs of group night while runner-a is stopped: the call goes to runner-b.
