# KNOWLEDGE-2 (work in progress)

Built: the owner's answer to KNOWLEDGE-P1 (D). The provider `builtin` of a model-provider connection; the Gateway's `embeddings` slot under
`embedding-model` / `knowledge` in `gateway/bindings.yaml`, checked by `EmbeddingModelKindHook`; `GatewayEmbeddings` resolves the slot, releases a
model only when no call uses it, and disposes a model whose opening fails. Tests in `GatewayKnowledgeTests`, `ModelProviderTests`,
`EmbeddingRecordingTests`, `ConsoleKnowledgeIndexTests`.

Left: the docs (knowledge.md, channel-bindings.md, ui-editors.md, the Onnx README, formats.json, release notes, ci-lessons), the subject file
(P1 out, KNOWLEDGE-12 and KNOWLEDGE-25 rows), the checks, then the pull request.

Choice: the slot sits under the kind `embedding-model` and the name `knowledge` (the module), because a binding needs a registered kind and a
name no definition of that kind can have (a model is published under its catalog name). Example: an administrator sends
`PUT /api/v1/bindings/prod/embedding-model/knowledge {"slots": {"embeddings": "builtin/all-minilm-l6-v2"}}` and `prod` embeds with it.
