using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// The suite-wide audit of a service's operations, as <see cref="CommandSurface"/> is for its commands: each problem is one sentence naming the product and the operation. A product's test keeps the list
/// empty, and keeps <see cref="Golden"/> equal to a file, so that offering an operation to agents, or changing what one may touch, is a line someone sees in a review.
/// </summary>
public static class OperationSurface
{
    /// <summary>
    /// What is wrong with the operations: anything <see cref="OperationCatalog"/> refuses, an output schema with an open part (an object that allows properties it does not list), and a handler that
    /// checks a role itself instead of leaving it to the decision point (<see cref="RoleChecks"/>). An operation marked as storing roles (<see cref="Operation.StoresRoles"/>) may use the type
    /// <c>ServerRole</c> in its handler, and every other role check is still reported for it.
    /// </summary>
    public static IReadOnlyList<string> Audit(string product, IEnumerable<Operation> operations)
    {
        var problems = new List<string>();
        var list = operations.ToList();
        foreach (var operation in list)
        {
            if (OperationCatalog.Problem(operation) is { } problem) { problems.Add($"{product}: {problem}"); continue; }
            foreach (var open in OperationJson.OpenParts(operation.OutputSchema))
                problems.Add($"{product} {operation.Name}: its output schema is open at {open}; an output lists every property it has.");
            if (RoleChecks.Find(operation.Handler.Method, storesRoles: operation.StoresRoles) is { } check)
                problems.Add($"{product} {operation.Name}: its handler checks a role itself ({check}); the decision point checks the role the operation names, and nothing else may.");
        }
        try { _ = new OperationCatalog(list); }
        catch (ArgumentException ex) { problems.Add($"{product}: {ex.Message}"); }
        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The names of the operations marked as storing roles (<see cref="Operation.StoresRoles"/>), in their order: the ones the audit lets use the type <c>ServerRole</c>, listed so each is reviewed.</summary>
    public static IReadOnlyList<string> RoleStoring(IEnumerable<Operation> operations) => [.. operations.Where(o => o.StoresRoles).Select(o => o.Name)];

    /// <summary>The operations as tools, one line each in their order: <c>tool_name  traits</c>, the same lines <see cref="CommandSurface.Golden"/> writes for commands.</summary>
    public static string Golden(IEnumerable<Operation> operations)
    {
        var text = new StringBuilder();
        foreach (var operation in operations)
            text.Append(operation.ToolName).Append("  ").Append(operation.Traits.Names().Count == 0 ? "-" : string.Join(',', operation.Traits.Names())).Append('\n');
        return text.ToString();
    }
}

/// <summary>
/// Finds a role check in a handler by reading the code it runs: the handler's own method, and the methods of the same assembly it calls (async and lambda bodies included), a few calls deep. A role check is a
/// call to the role tables of the trust library (<c>ServerRoles</c>, <c>ManagementAuthorization</c>), to <c>IsInRole</c>, a read of <see cref="OperationCaller.Roles"/>, or any use of the type <c>ServerRole</c>
/// (left out for a handler that stores roles as data and checks none, which may also call <c>ServerRoles.Names</c> and <c>ServerRoles.TryParse</c> to keep and show them).
/// It reads instructions and resolves the members they name; it never runs the handler.
/// </summary>
public static class RoleChecks
{
    private const int Depth = 6;

    private const string RoleType = "DbDataKit.Web.Trust.ServerRole";

    private static readonly HashSet<string> RoleTables = new(StringComparer.Ordinal)
    {
        "DbDataKit.Web.Trust.ServerRoles",
        "DbDataKit.Web.Trust.ManagementAuthorization",
    };

    /// <summary>The calls of <c>ServerRoles</c> that turn roles into names and names into roles: allowed to an operation that stores roles, a check for any other.</summary>
    private static readonly HashSet<string> RoleNameConversions = new(StringComparer.Ordinal) { "Names", "TryParse" };

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    /// <summary>The first role check found, in words (<c>calls ServerRoles.Allows</c>), or null when there is none.</summary>
    /// <param name="handler">The handler's method.</param>
    /// <param name="storesRoles">True for an operation that stores roles as data: a use of the type <c>ServerRole</c> is not a check, and the other checks are still found.</param>
    public static string? Find(MethodInfo handler, bool storesRoles = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var assembly = handler.Module.Assembly;
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<(MethodBase Method, int Depth)>();
        queue.Enqueue((handler, 0));
        while (queue.TryDequeue(out var next))
        {
            if (!seen.Add(next.Method)) continue;
            if (Scan(next.Method, assembly, next.Depth, queue, storesRoles) is { } found) return found;
        }
        return null;
    }

    private static string? Scan(MethodBase method, Assembly assembly, int depth, Queue<(MethodBase, int)> queue, bool storesRoles)
    {
        bool IsRole(Type type) => !storesRoles && IsRoleType(type);

        byte[]? il;
        try { il = method.GetMethodBody()?.GetILAsByteArray(); }
        catch (InvalidOperationException) { return null; }
        if (il is null) return null;
        var module = method.Module;
        var typeArguments = method.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;

        void Follow(MethodBase target)
        {
            if (depth >= Depth || target.Module.Assembly != assembly) return;
            queue.Enqueue((target, depth + 1));
        }
        void FollowStateMachine(Type? type)
        {
            if (type is null || type.Assembly != assembly || !typeof(IAsyncStateMachine).IsAssignableFrom(type)) return;
            if (type.GetMethod(nameof(IAsyncStateMachine.MoveNext), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } moveNext) Follow(moveNext);
        }

        var i = 0;
        while (i < il.Length)
        {
            short value = il[i++];
            if (value == 0xFE && i < il.Length) value = (short)(0xFE00 | il[i++]);
            if (!Codes.TryGetValue(value, out var code)) return null;   // not an instruction this reader knows: stop rather than read operands at the wrong place
            var size = code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok)
            {
                MemberInfo? member;
                try { member = module.ResolveMember(BitConverter.ToInt32(il, i), typeArguments, methodArguments); }
                catch (ArgumentException) { member = null; }
                switch (member)
                {
                    case MethodBase called:
                        if (RoleCheckOf(called, storesRoles) is { } check) return check;
                        Follow(called);
                        FollowStateMachine(called.DeclaringType);
                        if (called.IsGenericMethod) foreach (var argument in called.GetGenericArguments()) FollowStateMachine(argument);
                        break;
                    case FieldInfo field:
                        if (IsRole(field.FieldType)) return $"reads the field {field.DeclaringType?.Name}.{field.Name} of type ServerRole";
                        FollowStateMachine(field.DeclaringType);
                        break;
                    case Type type when IsRole(type):
                        return "uses the type ServerRole";
                }
            }
            i += size;
        }
        return null;
    }

    private static string? RoleCheckOf(MethodBase called, bool storesRoles)
    {
        var declaring = called.DeclaringType;
        if (declaring == typeof(OperationCaller) && called.Name == "get_Roles") return "reads OperationCaller.Roles";
        // an operation that stores roles turns them into names and back to keep and show them, which compares nothing
        if (storesRoles && declaring?.FullName == "DbDataKit.Web.Trust.ServerRoles" && RoleNameConversions.Contains(called.Name)) return null;
        if (declaring?.FullName is { } name && RoleTables.Contains(name)) return $"calls {declaring.Name}.{called.Name}";
        if (called.Name == "IsInRole") return $"calls {declaring?.Name}.IsInRole";
        if (storesRoles) return null;
        if (declaring?.FullName == RoleType) return $"calls {declaring.Name}.{called.Name}";
        if (called is MethodInfo method && IsRoleType(method.ReturnType)) return $"calls {declaring?.Name}.{called.Name}, which gives a ServerRole";
        if (called.GetParameters().FirstOrDefault(p => IsRoleType(p.ParameterType)) is not null) return $"calls {declaring?.Name}.{called.Name} with a ServerRole";
        return null;
    }

    private static bool IsRoleType(Type type)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? (type.IsByRef ? type.GetElementType()! : type);
        return plain.FullName == RoleType;
    }
}
