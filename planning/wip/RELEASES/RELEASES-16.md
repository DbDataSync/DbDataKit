# RELEASES-16: work in progress

No product code is changed. The task stops on one question: the Gateway cannot know the group part of the Runner's id.

## What the code does

- A Store model's package names the model `model-<name>/entity-model:<name>`. The Runner that runs it turns that into
  `dbdatakit://<Runner's group>~<channel>/entity-model/model-<name>/<name>`. The Runner's group is the `group:` line of its `server.yaml`,
  `main` without one (`RunnerDeploymentLineage`, `ServerGroup`).
- The Gateway names the served model `dbdatakit://<Gateway's group>/entity-model/<name>`. Its group is the instance id kept in its state,
  `gateway-<guid>` (`GatewayManagementHost`, `GroupIdentity.InstanceId`, `EntityModelLineage.Design`).
- The channel is known: the Gateway serves entity models from `prod` only (`PublishedEntityModels`, `DefinitionStore.Current`).
- The project is known: `ModelDeployPackage.NameOf(model)`.
- The Runner's group is not known: a publish of a model to the Gateway carries the model's text, its data source, the client and the slots,
  and the model's package is published to a Runner in a separate step.

So the new form on the Gateway alone gives two nodes still. A person publishes `territories` to a Runner and to a Gateway and opens Lineage:
`dbdatakit://main~prod/entity-model/model-territories/territories` (from the Runner) and
`dbdatakit://gateway-1a2b~prod/entity-model/model-territories/territories` (from the Gateway). Their tables already join.

## Question

How do the two nodes become one?

- A. The Gateway uses the new form with its own group, and the console's join (`ConsoleLineage`) makes a Runner's and a Gateway's entity-model
  nodes of one channel, project and name one node. No stored format changes, and models already published join too. Recommended.
- B. The publish to the Gateway also says which Runner group runs the model's package, the Gateway keeps it with the version and names the node
  with it. The ids match exactly; the published definition gets a field, the deploy has to know or ask for the Runner, and a model published
  by hand has none.
