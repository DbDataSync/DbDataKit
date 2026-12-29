# KNOWLEDGE-2: work in progress

## Built so far

- The Gateway module `knowledge` (`GatewayModules.Knowledge`), the kinds `knowledge-project` and `embedding-model` in the Gateway's registry, the
  follower hands knowledge projects to `GatewayKnowledge`, a pass stages staged versions, reports status and activates when every live instance is ready.
- `GatewayEmbeddings`: the built-in model published to the channel as `embedding-model` is the channel's embedding model.
- `KnowledgeProjectModule.Apply` writes words only (no model asked); the background step embeds.

## Not built yet

- Tests in DbDataGateway.Tests, docs, release notes, proposal.

## Choices

- The embedding model of a channel is the `embedding-model` definition published to it (built-in ONNX model, no outside system). Example: an
  administrator publishes `all-minilm-l6-v2` to `prod`; the next pass of each Gateway instance writes its files from the state, checks their hashes and
  embeds the served projects' chunks. Significant (adds ONNX Runtime to the Gateway): a proposal.
