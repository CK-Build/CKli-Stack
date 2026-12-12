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
/// "ckli branch deprecate dev/mike": every published version of a branch's line, in every repository of the World.
/// </summary>
[TestFixture]
public class BranchDeprecationTests
{
    [Test]
    public async Task deprecating_a_branch_deprecates_its_versions_in_the_World_Async()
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
        var coreMike = GetTagNames( core ).Where( t => t.Contains( "-mike" ) ).ToList();
        var appMike = GetTagNames( app ).Where( t => t.Contains( "-mike" ) ).ToList();
        coreMike.ShouldNotBeEmpty();
        appMike.ShouldNotBeEmpty();

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "deprecate", "stable", "--immediate" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "is the stable branch" ) );
        }
        // A [World] command: the current folder (here, the X-App repository) doesn't matter, X-Core is deprecated too.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, app.Root, "branch", "deprecate", "dev/mike", "--immediate", "--reason", "Abandoned." )).ShouldBeTrue();

        foreach( var r in new[] { core, app } )
        {
            var tags = GetTagNames( r );
            tags.Where( t => t.Contains( "-mike" ) ).ShouldAllBe( t => t.EndsWith( "+deprecated" ), "Every 'mike' version is dead." );
            tags.ShouldContain( t => t.Contains( "-mike" ) );
            tags.ShouldContain( "v1.0.0", "The stable versions are not touched." );
        }

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "deprecate", "mike", "--days", "3" )).ShouldBeTrue();
            logs.ShouldContain( "No published version of branch 'mike' to deprecate." );
        }
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "deprecate", "no-such-branch", "--days", "3" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "Invalid branch name 'no-such-branch'." ) );
        }
    }

    /// <summary>
    /// A branch that is not opened anymore (closed or discarded) can still have published versions: they can be deprecated.
    /// </summary>
    [Test]
    public async Task deprecating_a_branch_that_is_not_opened_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var core = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "open", "explo/ucc", "--parent", "stable", "--link", "Full" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( core.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        GetTagNames( core ).ShouldContain( t => t.Contains( ".ucc" ) );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "discard", "explo/ucc" )).ShouldBeTrue();

        // The "-d" short flag is "--dry-run".
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "deprecate", "explo/ucc", "--immediate", "-d" )).ShouldBeTrue();
            logs.ShouldContain( "Branch 'explo/ucc' is not opened: deprecating the published versions of its line." );
            logs.ShouldContain( l => l.StartsWith( "Would deprecate " ) && l.EndsWith( " version(s) of branch 'explo/ucc'." ) );
        }
        GetTagNames( core ).ShouldNotContain( t => t.EndsWith( "+deprecated" ) );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "deprecate", "explo/ucc", "--immediate" )).ShouldBeTrue();
        var tags = GetTagNames( core );
        tags.Where( t => t.Contains( ".ucc" ) ).ShouldAllBe( t => t.EndsWith( "+deprecated" ), "Every 'ucc' version is dead." );
        tags.ShouldContain( "v1.0.0", "The stable versions are not touched." );
    }

    /// <summary>
    /// "ckli version deprecate" is a [Repo] command: it only takes a version of the repository it is run from.
    /// </summary>
    [Test]
    public async Task version_deprecate_only_takes_a_version_of_the_current_repository_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var core = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "open", "mike" )).ShouldBeTrue();

        // Not in a repository.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "deprecate", "1.0.0", "--immediate" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "'ckli version deprecate' is a [Repo] command" ) && l.Contains( "is the root of World" ) );
        }
        // A package instance.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "deprecate", "X.Core@1.0.0", "--immediate" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "'X.Core@1.0.0' is a package instance, not a version" )
                                     && l.Contains( "'ckli version deprecate 1.0.0 --package X.Core'" )
                                     && l.Contains( "'ckli package deprecate X.Core'" ) );
        }
        // A branch.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, core.Root, "version", "deprecate", "dev/mike", "--immediate" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "'dev/mike' is a branch: use 'ckli branch deprecate dev/mike'" ) );
        }
    }

    static string[] GetTagNames( FakeBuildRepo repo )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return [.. r.Tags.Select( t => t.FriendlyName )];
    }
}
