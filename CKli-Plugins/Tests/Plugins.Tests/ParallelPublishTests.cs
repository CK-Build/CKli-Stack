using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The repositories of a roadmap are published concurrently (bounded by "--max-dop"), each one once all its
/// upstreams have been published. These tests use the fake build harness only
/// (<see cref="CKliBuildPluginTestHelperExtensions.CKliCreateFakeBuildTestEnvAsync"/>).
/// </summary>
public class ParallelPublishTests
{
    /// <summary>
    /// A diamond: X-Left and X-Right are siblings (both consume X-Core) and X-Top consumes both of them.
    /// Every repository reaches its remote whatever the degree of parallelism.
    /// </summary>
    [TestCase( "1" )]
    [TestCase( "4" )]
    public async Task diamond_is_fully_published_Async( string maxDop )
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        var rLeft = await world.CreateRepoAsync( "X-Left", "v1.0.0", references: [rCore] ).ConfigureAwait( false );
        var rRight = await world.CreateRepoAsync( "X-Right", "v1.0.0", references: [rCore] ).ConfigureAwait( false );
        var rTop = await world.CreateRepoAsync( "X-Top", "v1.0.0", references: [rLeft, rRight] ).ConfigureAwait( false );

        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--max-dop", maxDop )).ShouldBeTrue();

        foreach( var name in new[] { "X-Core", "X-Left", "X-Right", "X-Top" } )
        {
            RemoteVersionTags( stack, name ).ShouldNotBeEmpty( $"'{name}' must have been published." );
        }
    }

    /// <summary>
    /// X-Broken's remote refuses its branch push: its publication fails after its packages and its version tag have
    /// been pushed, and the tag is compensated (removed from the remote). Its consumer X-Top is not even
    /// attempted, while X-Core, their upstream, is published. X-Sibling (a sibling of X-Broken) may or may not have
    /// been published: it runs concurrently and nothing is said about it.
    /// </summary>
    [Test]
    public async Task a_failed_publication_skips_its_consumers_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        var rBroken = await world.CreateRepoAsync( "X-Broken", "v1.0.0", references: [rCore] ).ConfigureAwait( false );
        await world.CreateRepoAsync( "X-Sibling", "v1.0.0", references: [rCore] ).ConfigureAwait( false );
        await world.CreateRepoAsync( "X-Top", "v1.0.0", references: [rBroken] ).ConfigureAwait( false );

        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();

        // Breaks the X-Broken publication: its remote holds a "dev/stable/blocker" branch, so a "dev/stable" branch
        // cannot be created there (a reference cannot also be a folder of references) and the branch push (after the
        // tag push) is refused. The pull that the publication does first has no local branch to merge it into: it
        // is not affected.
        string localTag;
        using( var e = rBroken.CreateEditor() )
        {
            localTag = e.GitRepository.Repository.Tags.Select( t => t.FriendlyName ).Single( n => n.StartsWith( "local/" ) );
        }
        using( var bare = new LibGit2Sharp.Repository( stack.Remotes.GetUriFor( "X-Broken" ).LocalPath ) )
        {
            bare.Refs.Add( "refs/heads/dev/stable/blocker", bare.Head.Tip.Id );
        }

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeFalse();
            logs.ShouldContain( "Unable to publish 'X-Broken'." );
            logs.ShouldContain( "Publication of 'X-Top' skipped: one of its upstream publications failed." );
        }
        RemoteVersionTags( stack, "X-Core" ).ShouldNotBeEmpty();
        RemoteVersionTags( stack, "X-Top" ).ShouldBeEmpty();

        // The X-Broken compensation ran: its pushed version tag is removed from the remote and it is "local/" again.
        RemoteVersionTags( stack, "X-Broken" ).ShouldBeEmpty();
        using( var e = rBroken.CreateEditor() )
        {
            e.GitRepository.Repository.Tags[localTag].ShouldNotBeNull();
        }
    }

    /// <summary>
    /// The fake nuget.org feed fails (its folder is replaced by a file): it is closed and the Signature-OpenSource feed
    /// still receives the packages of X-Core and of its consumer X-Top, while nothing is released. Once the feed
    /// works again, a new publication pushes the missing packages and releases both.
    /// </summary>
    [Test]
    public async Task a_failing_feed_is_closed_and_the_other_feeds_go_on_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        await world.CreateRepoAsync( "X-Top", "v1.0.0", references: [rCore] ).ConfigureAwait( false );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null );

        var (nugetOrgFeed, sosFeed) = Helper.GetFakeFeedPaths( testEnv.Path );
        var nugetOrgBefore = FeedPackages( nugetOrgFeed );
        var sosBefore = FeedPackages( sosFeed );
        // Breaks the fake nuget.org: its folder becomes a file.
        var brokenFolder = nugetOrgFeed.Path + ".moved";
        Directory.Move( nugetOrgFeed, brokenFolder );
        File.WriteAllText( nugetOrgFeed, "Not a feed." );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeFalse();
            logs.ShouldContain( "Failed to push packages to feed 'NuGet': nothing more is pushed to it, the other feeds go on." );
            logs.ShouldContain( t => t.StartsWith( "The feed(s) 'NuGet' failed and have been closed: 2 repositories have been pushed to the other feeds only" ) );
            logs.ShouldNotContain( t => t.Contains( "skipped: one of its upstream publications failed" ) );
        }
        // The other feed received the packages of both repositories, nothing is released.
        var sosNew = FeedPackages( sosFeed ).Except( sosBefore ).ToArray();
        sosNew.Length.ShouldBeGreaterThanOrEqualTo( 2 );
        RemoteVersionTags( stack, "X-Core" ).ShouldBeEmpty();
        RemoteVersionTags( stack, "X-Top" ).ShouldBeEmpty();

        // The feed works again: the next publication pushes the missing packages and releases both.
        File.Delete( nugetOrgFeed );
        Directory.Move( brokenFolder, nugetOrgFeed );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        FeedPackages( nugetOrgFeed ).Except( nugetOrgBefore ).ShouldBe( sosNew, ignoreOrder: true );
        RemoteVersionTags( stack, "X-Core" ).ShouldNotBeEmpty();
        RemoteVersionTags( stack, "X-Top" ).ShouldNotBeEmpty();
    }

    // The "package@version" of a fake feed (a folder per package, a folder per version).
    static string[] FeedPackages( string feed )
    {
        return Directory.GetDirectories( feed )
                        .SelectMany( p => Directory.GetDirectories( p ).Select( v => $"{Path.GetFileName( p )}@{Path.GetFileName( v )}" ) )
                        .ToArray();
    }

    static string[] RemoteVersionTags( FakeBuildStack stack, string repoName )
    {
        using var bare = new LibGit2Sharp.Repository( stack.Remotes.GetUriFor( repoName ).LocalPath );
        return bare.Tags.Select( t => t.FriendlyName ).Where( n => n.StartsWith( 'v' ) && !n.EndsWith( "+fake" ) ).ToArray();
    }
}
