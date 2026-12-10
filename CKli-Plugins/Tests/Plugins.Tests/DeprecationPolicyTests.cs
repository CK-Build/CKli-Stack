using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.Linq;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The World-wide deprecation policy: the "Keep*" attributes of the VersionTag plugin, configured with "ckli plugin set".
/// </summary>
[TestFixture]
public class DeprecationPolicyTests
{
    static async Task<(FakeBuildTestEnv Env, FakeBuildWorld World, FakeBuildRepo Core)> SetupAsync()
    {
        var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var core = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        await CKliCommands.ExecAsync( TestHelper.Monitor, core.Root, "exec", "git", "branch", "dev/stable" );
        TestHelper.TouchAndCommit( core.WorkingFolderPath, branchName: "dev/stable" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( core.WorkingFolderPath, branchName: "dev/stable" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeTrue();
        GetTagNames( core ).Count( t => t.Contains( "--ci." ) ).ShouldBe( 2 );
        return (testEnv, world, core);
    }

    [Test]
    public async Task no_policy_by_default_and_the_policy_can_be_disabled_Async()
    {
        var (testEnv, world, core) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        GetTagNames( core ).Where( t => t.Contains( "--ci." ) ).ShouldAllBe( t => !t.EndsWith( "+deprecated" ), "No policy." );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepSupersededCI", "false" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "DeprecationPolicyEnabled", "false" )).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup" )).ShouldBeTrue();
            logs.ShouldContain( "The deprecation policy is disabled (DeprecationPolicyEnabled=false)." );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "unset", "DeprecationPolicyEnabled" )).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup", "--dry-run" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "The deprecation policy would deprecate 2 version(s) for 30 days:" )
                                     && l.Contains( "superseded by v1.0.1" ) );
        }
        GetTagNames( core ).ShouldNotContain( t => t.EndsWith( "+deprecated" ), "Dry run." );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepLastCICount", "-1" )).ShouldBeFalse();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "DeprecationDays", "x" )).ShouldBeFalse();
    }

    [Test]
    public async Task the_superseded_CI_builds_are_deprecated_after_a_regular_publish_Async()
    {
        var (testEnv, world, core) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepSupersededCI", "false" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "DeprecationDays", "0" )).ShouldBeTrue();

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        var tags = GetTagNames( core );
        tags.ShouldContain( "v1.0.1" );
        tags.Where( t => t.Contains( "--ci." ) ).ShouldAllBe( t => t.EndsWith( "+deprecated" ), "Dead and cleaned: only the +deprecated tags remain." );
        tags.Count( t => t.Contains( "--ci." ) ).ShouldBe( 2 );
    }

    [Test]
    public async Task only_the_last_CI_builds_are_kept_Async()
    {
        var (testEnv, world, core) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepLastCICount", "1" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup" )).ShouldBeTrue();
        var ci = GetTagNames( core ).Where( t => t.Contains( "--ci." ) ).Order().ToList();
        ci.Count( t => t.EndsWith( "+deprecated" ) ).ShouldBe( 1, "The older CI build is deprecated." );
        ci.Count( t => !t.EndsWith( "+deprecated" ) ).ShouldBe( 2, "Not expired: the older keeps its regular tag, the last one is kept." );
    }

    [Test]
    public async Task the_versions_of_a_closed_branch_are_deprecated_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var core = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        var app = await world.CreateRepoAsync( "X-App", "v1.0.0", default, core ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "open", "mike", "--link", "Full" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( core.WorkingFolderPath, branchName: null );
        TestHelper.TouchAndCommit( app.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepClosedBranchVersions", "false" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "DeprecationDays", "0" )).ShouldBeTrue();

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup", "--dry-run" )).ShouldBeTrue();
            logs.ShouldContain( "The deprecation policy selects no version.", "'mike' is opened." );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, app.Root, "branch", "close", "mike" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup" )).ShouldBeTrue();
        foreach( var r in new[] { core, app } )
        {
            var tags = GetTagNames( r );
            tags.ShouldContain( t => t.Contains( "-mike" ) );
            tags.Where( t => t.Contains( "-mike" ) ).ShouldAllBe( t => t.EndsWith( "+deprecated" ) );
            tags.ShouldContain( "v1.0.0" );
        }
    }

    /// <summary>
    /// A version that a living release consumes is kept: deprecating it would propagate to that release. Once the
    /// consumer moves on (and its own older build is selected), the version is selected too.
    /// </summary>
    [Test]
    public async Task a_version_consumed_by_a_living_release_is_kept_Async()
    {
        var (testEnv, world, core) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        // A build always moves a consumer to the latest version of the World: X-App's CI releases are tagged by hand,
        // its only one consuming X-Core's older CI build.
        var app = await world.CreateRepoAsync( "X-App", "v0.1.0" ).ConfigureAwait( false );
        TagCIRelease( app, "v0.1.1--ci.1", "X.Core@1.0.1--ci.1" );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "KeepLastCICount", "1" )).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup", "--dry-run" )).ShouldBeTrue();
            logs.ShouldContain( "The deprecation policy selects no version.", "X-App's last CI build is kept, and it consumes X-Core's ci.1." );
        }

        // X-App moves on: its older build is selected, and so is X-Core's ci.1.
        TagCIRelease( app, "v0.1.1--ci.2", "X.Core@1.0.1--ci.2" );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup", "--dry-run" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "The deprecation policy would deprecate 2 version(s)" )
                                     && l.Contains( "X-Core/v1.0.1--ci.1: Deprecation policy: older CI build." )
                                     && l.Contains( "X-App/v0.1.1--ci.1: Deprecation policy: older CI build." ) );
        }
    }

    // A published CI release of the default project of the repository, on a new commit.
    static void TagCIRelease( FakeBuildRepo repo, string tagName, string consumed )
    {
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: null );
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        var produced = repo.RepositoryName.Replace( '-', '.' );
        r.Tags.Add( tagName,
                    r.Head.Tip,
                    new LibGit2Sharp.Signature( "Test", "test@test.org", System.DateTimeOffset.UtcNow ),
                    $"1 Consumed Packages: {consumed}\n1 Produced Packages: {produced}\n0 Asset Files: \n" );
    }

    static string? GetTagMessage( FakeBuildRepo repo, string tagName )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return r.Tags[tagName]?.Annotation?.Message;
    }

    static string[] GetTagNames( FakeBuildRepo repo )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return [.. r.Tags.Select( t => t.FriendlyName )];
    }
}
