namespace DbDataKit.State;

/// <summary>
/// The <c>bindings</c> module of the console. Its one table, <c>posture_choice</c>, held the confirmations of the console's delivery channels; they are a field of the
/// channel's entry in <c>bindings.yml</c> now, so the module's last migration drops the table and the module holds nothing. It stays so that the drop runs on a database
/// that has the table. Migrations are appended, never edited.
/// Design: docs/channel-bindings.md#productions-connection-in-a-non-production-release-channel-ix17
/// </summary>
public static class BindingPostureModule
{
    public const string Name = "bindings";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Install,
        [
            """
            -- A loosened default of a binding, recorded: scope names the binding (bindings/<section>/<slot>/<release channel>), setting what was loosened; who chose it, when, and why.
            CREATE TABLE {table:posture_choice} (
                scope         {{key}} NOT NULL,
                setting       {{key}} NOT NULL,
                chosen_by     {{key}} NOT NULL,
                chosen_at     {{time}} NOT NULL,
                note          {{text}} NULL,
                PRIMARY KEY (scope, setting)
            );
            """,
            """
            -- the confirmations are a field of the delivery channel's entry in bindings.yml
            DROP TABLE {table:posture_choice};
            """,
        ]);
}
