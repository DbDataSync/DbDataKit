using DbDataKit.Testing.State;
namespace DbDataKit.State.Tests;

/// <summary>
/// One account per person: the key is a vouched address, matched case-insensitively; a SAM name is never a key; an address nobody vouched for is never a key; an address one account holds is refused to another.
/// On every engine the stores run on, so the unique index on the key (a filtered index on SQL Server) is exercised where the shared engines are up. How a sign-in from Windows or Entra finds its account
/// by that key is the identity home's (<c>ExternalSignIns</c>, tested in the identity library).
/// </summary>
public sealed class ModuleAccountLinkingTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private StateDatabase Open(string engine, TimeProvider? time = null) => _engines.Create(engine).Open([IdentityModule.Module, NotificationsModule.Module], StateScope.Install, time: time);


    [Theory]
    [InlineData("ada@example.com", "ada@example.com")]
    [InlineData("Ada@Example.COM", "ada@example.com")]
    [InlineData("  ADA@EXAMPLE.COM \t", "ada@example.com")]
    [InlineData("Ada.Lovelace@corp.example.com", "ada.lovelace@corp.example.com")]
    [InlineData("ada@corp", "ada@corp")]                       // a UPN suffix need not have a dot
    [InlineData("ÄDA@Example.com", "äda@example.com")]
    [InlineData("I@X.example", "i@x.example")]                  // invariant, not Turkish, casing
    public void An_address_is_trimmed_and_lower_cased_into_its_key(string address, string key) => Assert.Equal(key, AccountKey.Normalize(address));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ada")]
    [InlineData("ada@")]
    [InlineData("@example.com")]
    [InlineData("a@b@example.com")]
    [InlineData("ada lovelace@example.com")]
    [InlineData("ada@example..com")]
    [InlineData("ada@.example.com")]
    [InlineData("Ada <ada@example.com>")]
    [InlineData("CORP\\ada")]                                   // a SAM name is not an address
    [InlineData("corp\\ada@example.com")]
    public void Something_that_is_not_an_address_has_no_key(string? address) => Assert.Null(AccountKey.Normalize(address));

    [Fact]
    public void A_sam_name_is_recognised_and_is_never_the_same_key_as_the_upn()
    {
        Assert.True(AccountKey.IsSamName("CORP\\ada"));
        Assert.False(AccountKey.IsSamName("ada@corp.example.com"));
        // no guessing of a suffix: CORP\ada does not become ada@corp or ada@corp.local
        Assert.NotEqual(AccountKey.Normalize("ada@corp"), AccountKey.Normalize("CORP\\ada"));
        Assert.Null(AccountKey.Normalize("CORP\\ada"));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_verified_address_finds_its_account_whatever_the_case(string engine)
    {
        var users = new IdentityUserStore(Open(engine));
        var ada = users.CreateUser("Ada Lovelace", "ada@example.com", emailVerified: true);
        Assert.Equal(ada.Id, users.FindByEmail("ADA@EXAMPLE.COM")!.Id);
        Assert.Equal("ada@example.com", users.Get(ada.Id)!.EmailKey);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void An_address_one_account_holds_is_refused_to_another_and_to_an_invitation(string engine)
    {
        var database = Open(engine);
        var users = new IdentityUserStore(database);
        var ada = users.CreateUser("Ada", "ada@example.com", emailVerified: true);
        var bob = users.CreateUser("Bob", "bob@example.com", emailVerified: true);

        var refused = Assert.Throws<AccountConflictException>(() => users.SetVerifiedEmail(bob.Id, "ADA@example.com"));
        Assert.Equal(ada.Id, refused.OtherUserId);
        Assert.Throws<AccountConflictException>(() => users.CreateUser("Ada again", "ada@EXAMPLE.com", emailVerified: true));
        Assert.Equal("bob@example.com", users.Get(bob.Id)!.Email);
        Assert.Equal(2, users.List().Count);

        // an administrator inviting the same address (any case) as a new user is told which account has it
        var invited = Assert.Throws<AccountConflictException>(() => new IdentityInviteStore(database).Create(email: "Ada@Example.com"));
        Assert.Contains("already belongs to", invited.Message);
        Assert.Equal(ada.Id, invited.OtherUserId);
        Assert.Empty(new IdentityInviteStore(database).ListOutstanding());
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void An_address_nobody_vouched_for_neither_finds_an_account_nor_is_found_by_one(string engine)
    {
        var users = new IdentityUserStore(Open(engine));
        // typed by whoever redeemed an invitation
        var typed = users.CreateUser("Mallory", "ceo@example.com");
        Assert.False(typed.EmailVerified);
        Assert.Null(typed.EmailKey);
        Assert.Null(users.FindByEmail("ceo@example.com"));

        // so a second account may say the same address, and only the vouched one is found by it
        var real = users.CreateUser("The CEO", "ceo@example.com", emailVerified: true);
        Assert.Equal(real.Id, users.FindByEmail("ceo@example.com")!.Id);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void An_invitation_carries_the_address_an_administrator_entered(string engine)
    {
        var database = Open(engine);
        var invites = new IdentityInviteStore(database);
        var minted = invites.Create(email: "  New.Person@Example.com ");

        Assert.Equal("New.Person@Example.com", invites.Find(minted.Code)!.Email);
        Assert.Equal("New.Person@Example.com", invites.ListOutstanding().Single().Email);
        Assert.Throws<AccountConflictException>(() => invites.Create(email: "not an address"));
        var existing = new IdentityUserStore(database).CreateUser("Ada", null);
        Assert.Throws<ArgumentException>(() => invites.Create(forUserId: existing.Id, email: "ada@example.com"));
        Assert.Null(invites.Create(forUserId: existing.Id).Invite.Email);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void An_administrator_sets_an_address_and_the_account_is_then_found_by_it(string engine)
    {
        var users = new IdentityUserStore(Open(engine));
        var old = users.CreateUser("Old Local", "typed@example.com");
        Assert.False(users.Get(old.Id)!.EmailVerified);

        var set = users.SetVerifiedEmail(old.Id, "Old.Local@Example.com");
        Assert.True(set.EmailVerified);
        Assert.Equal(old.Id, users.FindByEmail("old.local@example.com")!.Id);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void The_database_itself_refuses_a_second_account_at_the_same_key_and_allows_many_without_one(string engine)
    {
        var database = Open(engine);
        void Insert(string id, string? key)
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command("identity", connection, "INSERT INTO {table:account} (id, display_name, email, enabled, created_at, email_key) VALUES ($id, 'x', NULL, $enabled, $at, $key);");
            cmd.Bind(database, "id", id).Bind(database, "enabled", true).Bind(database, "at", DateTimeOffset.Parse("2026-01-01T00:00:00Z")).Bind(database, "key", key, System.Data.DbType.String);
            cmd.ExecuteNonQuery();
        }

        Insert("a", "same@example.com");
        Assert.ThrowsAny<System.Data.Common.DbException>(() => Insert("b", "same@example.com"));
        Insert("c", null);
        Insert("d", null);          // many accounts with no vouched address: a filtered index, not one that treats null as a value
        Assert.Equal(3, new IdentityUserStore(database).List().Count);
    }
}
