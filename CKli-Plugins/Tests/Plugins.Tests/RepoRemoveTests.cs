using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.IO;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// "ckli repo remove" refuses a repository whose published versions are still alive (they may need a fix): every
/// package they produced, tombstones included, must be dead (deprecated and expired). They are listed,
/// "--allow-alive-versions" only warns.
/// </summary>
public class RepoRemoveTests
{
    /// <summary>
    /// The only published version of a repository is its current one: only its tombstones could be deprecated, the
    /// advice is to retire the projects. "--allow-alive-versions" removes the repository anyway, and doesn't need its clone.
    /// </summary>
    [Test]
    public async Task alive_versions_refuse_the_removal_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var one = await world.CreateRepoAsync( "X-One", "v1.0.0" ).ConfigureAwait( false );
        var two = await world.CreateRepoAsync( "X-Two", "v1.0.0" ).ConfigureAwait( false );
        var worldFile = world.WorldRoot.CurrentStackPath.AppendPart( "Test.xml" );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-One" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "1 published version(s) of 'X-One' are still alive: they may need a fix that can't be done once the repository is removed." )
                                     && l.Contains( "  v1.0.0: X.One (current version)" )
                                     && l.Contains( "'v1.0.0' is the current version: only its tombstones can be deprecated. Retire its projects ('ckli project retire')" )
                                     && l.EndsWith( "Use --allow-alive-versions to remove it anyway." ) );
            logs.ShouldContain( "Repository 'X-One' has not been removed." );
        }
        Directory.Exists( one.WorkingFolderPath ).ShouldBeTrue();
        File.ReadAllText( worldFile ).ShouldContain( "X-One" );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-One", "--allow-alive-versions" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "1 published version(s) of 'X-One' are still alive" )
                                     && l.EndsWith( "It is removed anyway (--allow-alive-versions)." ) );
        }
        Directory.Exists( one.WorkingFolderPath ).ShouldBeFalse();
        File.ReadAllText( worldFile ).ShouldNotContain( "X-One" );

        // Without its clone, the versions can't be checked: only "--allow-alive-versions" removes it without cloning it back.
        FileHelper.DeleteFolder( TestHelper.Monitor, two.WorkingFolderPath ).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Two", "--allow-alive-versions" )).ShouldBeTrue();
            logs.ShouldContain( "Repository 'X-Two' is not cloned: it is removed without checking its published versions (--allow-alive-versions)." );
        }
        Directory.Exists( two.WorkingFolderPath ).ShouldBeFalse();
        File.ReadAllText( worldFile ).ShouldNotContain( "X-Two" );
    }

    /// <summary>
    /// The workflow: every project is retired and the tombstones are published (v2.0.0, the current version). Every
    /// version is alive until all its packages are dead: a deprecation that has not expired is not enough. The current
    /// version can be deprecated because it only produced tombstones. A CI version is alive like the others, and
    /// deprecating "v1.0.1" deprecates its CI build "v1.0.1--ci.1".
    /// </summary>
    [Test]
    public async Task retired_and_dead_repository_can_be_removed_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var repo = await world.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await ProjectRetireTests.AddLibrariesAsync( repo ).ConfigureAwait( false );
        var worldFile = world.WorldRoot.CurrentStackPath.AppendPart( "Test.xml" );
        // The libraries are published as a CI version (v1.0.1--ci.1), then as v1.0.1.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();

        // Every package is retired and the tombstones are published (v2.0.0).
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "X.Libs,Lib.A,Lib.B,Lib.C", "--reason", "Obsolete.", "--with-tests" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Everything is retired." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();

        // Every version is alive, the tombstones too.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Libs" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "4 published version(s) of 'X-Libs' are still alive" )
                                     && l.Contains( "  v2.0.0: " )
                                     && l.Contains( "X.Libs (tombstone)" )
                                     && l.Contains( "(current version)" )
                                     && l.Contains( "  v1.0.1: " )
                                     && l.Contains( "  v1.0.1--ci.1: " )
                                     && l.Contains( "  v1.0.0: X.Libs" )
                                     && !l.Contains( "only its tombstones can be deprecated" )
                                     && l.Contains( "Deprecate them ('ckli package deprecate <package>', or 'ckli version deprecate <version>' in 'X-Libs')." ) );
        }
        // A deprecation that has not expired is not enough. "v1.0.1" covers "v1.0.1--ci.1".
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "version", "deprecate", "v1.0.1", "--days", "30" )).ShouldBeTrue();
            logs.ShouldContain( "Version tag 'v1.0.1--ci.1+deprecated' has been created in 'X-Libs'." );
        }
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Libs" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "4 published version(s) of 'X-Libs' are still alive" )
                                     && l.Contains( "Lib.B (deprecated until " )
                                     && l.Contains( "A deprecated package is alive until its expiration: wait for it, or expire it now ('--allow-update --immediate')." ) );
        }
        // Expiring them now kills them (the earlier expiration reaches the CI build).
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "version", "deprecate", "v1.0.1", "--allow-update", "--immediate" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "version", "deprecate", "v1.0.0", "--immediate" )).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Libs" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "1 published version(s) of 'X-Libs' are still alive" )
                                     && l.Contains( "  v2.0.0: " )
                                     && !l.Contains( "v1.0" ) );
        }
        // The current version only produced tombstones: it can be deprecated.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "version", "deprecate", "v2.0.0", "--immediate" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Libs" )).ShouldBeTrue();
        Directory.Exists( repo.WorkingFolderPath ).ShouldBeFalse();
        File.ReadAllText( worldFile ).ShouldNotContain( "X-Libs" );
    }
}
