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
/// A "--ci.0" is a second name of a release: same commit, same build. When its base is a published version, the
/// base's deprecation covers it. When its base is a "+fake", the "--ci.0" is the only published name: it is deprecated
/// under that name ("v2.0.0--ci.0+deprecated").
/// </summary>
public class CI0DeprecationTests
{
    static string[] GetTagNames( FakeBuildRepo repo )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return [.. r.Tags.Select( t => t.FriendlyName )];
    }

    [Test]
    public async Task the_ci0_of_a_fake_is_deprecated_under_its_name_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        // The "v2.0.0--ci.0" of a "v2.0.0+fake" is published.
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: "stable" );
        using( var e = rCore.CreateEditor() )
        {
            var git = e.GitRepository.Repository;
            git.Tags.Add( "v2.0.0+fake", git.Branches["stable"].Tip );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeTrue();
        GetTagNames( rCore ).ShouldContain( "v2.0.0--ci.0" );

        // The fake is not published: its "--ci.0" is.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "version", "deprecate", "v2.0.0", "--days", "30" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "Its published name is 'v2.0.0--ci.0'." ) );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "version", "deprecate", "v2.0.0--ci.0", "--days", "30" )).ShouldBeTrue();
        GetTagNames( rCore ).ShouldContain( "v2.0.0--ci.0+deprecated" );

        // The deprecation is read back (attached to the "+fake" base): the release is alive until it expires.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Core" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "  v2.0.0--ci.0: X.Core (deprecated until " ) );
        }
        // Once dead, its "--ci.0" tag is removed: the "+deprecated" one still describes the release.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "version", "deprecate", "v2.0.0--ci.0", "--allow-update", "--immediate" )).ShouldBeTrue();
        GetTagNames( rCore ).ShouldNotContain( "v2.0.0--ci.0" );
        GetTagNames( rCore ).ShouldContain( "v2.0.0--ci.0+deprecated" );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "repo", "remove", "X-Core" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( " published version(s) of 'X-Core' are still alive" ) && !l.Contains( "v2.0.0--ci.0" ) );
        }
    }

    /// <summary>
    /// The regular "v2.0.0" built on the commit of the "v2.0.0+fake" and its "v2.0.0--ci.0" replaces the fake: it is the
    /// base of the "--ci.0", and its deprecation covers it.
    /// </summary>
    [Test]
    public async Task the_ci0_of_a_published_version_is_covered_by_its_deprecation_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: "stable" );
        string fakeCommit;
        using( var e = rCore.CreateEditor() )
        {
            var git = e.GitRepository.Repository;
            fakeCommit = git.Branches["stable"].Tip.Sha;
            git.Tags.Add( "v2.0.0+fake", git.Branches["stable"].Tip );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        using( var r = new LibGit2Sharp.Repository( rCore.WorkingFolderPath ) )
        {
            r.Tags["v2.0.0"].ShouldNotBeNull().Target.Sha.ShouldBe( fakeCommit, "The regular version replaces the fake on its commit." );
            r.Tags["v2.0.0--ci.0"].ShouldNotBeNull();
        }
        // A newer version: v2.0.0 is no longer the current one.
        await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "exec", "git", "branch", "dev/stable" );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: "dev/stable" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "version", "deprecate", "v2.0.0--ci.0", "--days", "30" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "Version 'v2.0.0--ci.0' is the '--ci.0' name of 'v2.0.0' (same commit, same build)." ) );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "version", "deprecate", "v2.0.0", "--immediate" )).ShouldBeTrue();
        var tags = GetTagNames( rCore );
        tags.ShouldContain( "v2.0.0+deprecated" );
        tags.ShouldNotContain( "v2.0.0" );
        tags.ShouldNotContain( "v2.0.0--ci.0" );
    }
}
