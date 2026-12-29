using DbDataGateway.Server.Serving;
using DbDataKit.Knowledge.Onnx;
using DbDataKit.State.Api;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The hook of the <c>embedding-model</c> kind on the Gateway's shared publish API: the files of a model are published like any version, and the knowledge module's choice of model is a binding under the same kind,
/// <c>PUT /api/v1/bindings/{channel}/embedding-model/knowledge</c> with <c>{"slots": {"embeddings": "builtin/all-minilm-l6-v2"}}</c>, kept in the group's bindings file. A bind is refused with 400, naming what is wrong, when it is under
/// another name, names another slot or a model the Gateway does not offer, so the file holds only a binding the module can use. The files need not be published first: the module answers by words, and its health says why, until they are.
/// Design: docs/knowledge.md#the-gateways-knowledge-module
/// </summary>
public sealed class EmbeddingModelKindHook : IDefinitionKindHook
{
    public string Kind => ModelFiles.Kind;

    public void BeforeBind(BindingHookContext context)
    {
        CheckHolder(context);
        foreach (var (slot, boundTo) in context.Slots)
        {
            if (slot != GatewayEmbeddings.Slot)
                throw new DefinitionsRefusalException(400, $"The knowledge module has one slot, '{GatewayEmbeddings.Slot}'; '{slot}' is not one.");
            if (GatewayEmbeddings.Resolve(boundTo).Problem is { } problem) throw new DefinitionsRefusalException(400, problem);
        }
    }

    public void BeforeUnbind(BindingHookContext context) => CheckHolder(context);

    private static void CheckHolder(BindingHookContext context)
    {
        if (context.Name != GatewayEmbeddings.Holder)
            throw new DefinitionsRefusalException(400, $"An embedding model declares no slots. The model a channel's knowledge is embedded with is the slot '{GatewayEmbeddings.Slot}' of '{GatewayEmbeddings.Holder}': PUT /api/v1/bindings/{context.Channel}/{ModelFiles.Kind}/{GatewayEmbeddings.Holder}.");
    }
}
