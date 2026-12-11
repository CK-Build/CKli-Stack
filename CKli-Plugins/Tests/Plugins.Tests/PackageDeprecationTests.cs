using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// A deprecation can target some packages of a release ("version deprecate --package", "package deprecate"): the
/// release stays a regular one for its other packages, and the propagation follows the consumers of the deprecated
/// packages only. A consumer is deprecated as a whole.
/// <para>
/// X-Libs produces X.Libs, Lib.A, Lib.B and Lib.C. X-Consumer references X-Libs through its default project: it
/// consumes X.Libs, not Lib.B.
/// </para>
/// </summary>
public class PackageDeprecationTests
{
    static async Task<(FakeBuildTestEnv Env, FakeBuildWorld World, FakeBuildRepo Libs, FakeBuildRepo Consumer)> SetupAsync( bool immutableNuGetOrg = false )
    {
        var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: ( monitor, stackPath, plugins ) =>
        {
            Helper.ConfigureFakeFeeds( monitor, stackPath, plugins );
            if( immutableNuGetOrg )
            {
                plugins.Elements( "ArtifactHandler" ).Elements( "NuGet" ).Elements( "Feed" )
                       .First( f => (string?)f.Attribute( "Name" ) == "NuGet" )
                       .SetAttributeValue( "Retention", "Immutable" );
            }
        } ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var libs = await world.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await ProjectRetireTests.AddLibrariesAsync( libs ).ConfigureAwait( false );
        var consumer = await world.CreateRepoAsync( "X-Consumer", "v0.1.0", references: [libs] ).ConfigureAwait( false );
        // X-Libs v1.0.1 (with the libraries) and the X-Consumer release that consumes it.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        // X-Libs v1.0.2: v1.0.1 is no longer the current version.
        await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "exec", "git", "branch", "dev/stable" );
        TestHelper.TouchAndCommit( libs.WorkingFolderPath, branchName: "dev/stable" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        return (testEnv, world, libs, consumer);
    }

    static string? GetTagMessage( FakeBuildRepo repo, string tagName )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return r.Tags[tagName]?.Annotation?.Message;
    }

    static string[] GetTagNames( FakeBuildRepo repo )
    {
        using var r = new LibGit2Sharp.Repository( repo.WorkingFolderPath );
        return [.. System.Linq.Enumerable.Select( r.Tags, t => t.FriendlyName )];
    }

    [Test]
    public async Task some_packages_of_a_version_can_be_deprecated_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        var consumerTags = GetTagNames( consumer );

        // Lib.B is not consumed by X-Consumer: the propagation reaches nobody.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "--package", "Lib.B", "--days", "30", "--reason", "Lib.B is buggy." )).ShouldBeTrue();
        var message = GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull();
        message.ShouldContain( "Reason: Lib.B is buggy." );
        message.ShouldContain( "Packages: Lib.B" );
        // The release stays a regular one for its other packages.
        GetTagNames( libs ).ShouldContain( "v1.0.1" );
        GetTagNames( consumer ).ShouldBe( consumerTags, ignoreOrder: true );

        // The packages of the current version can't be deprecated (unless they are tombstones).
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.2", "-p", "Lib.B", "--days", "30" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "Version 'v1.0.2' is the current version of 'X-Libs': its package(s) 'Lib.B' cannot be deprecated." ) );
        }
        // A package that the version didn't produce is an error.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "--package", "Nope", "--days", "30" )).ShouldBeFalse();
        // The same packages again require --allow-update.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "--package", "Lib.B", "--days", "30" )).ShouldBeFalse();

        // X.Libs is consumed by X-Consumer: its release is deprecated as a whole.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "X.Libs", "--days", "30" )).ShouldBeTrue();
        message = GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull();
        message.ShouldContain( "Packages: Lib.B" );
        message.ShouldContain( "Packages: X.Libs" );
        var deprecatedConsumer = System.Linq.Enumerable.Where( GetTagNames( consumer ), t => t.EndsWith( "+deprecated" ) ).ShouldHaveSingleItem();
        var consumerMessage = GetTagMessage( consumer, deprecatedConsumer ).ShouldNotBeNull();
        consumerMessage.ShouldContain( "Reason: Deprecated by X-Libs/1.0.1 (X.Libs)" );
        consumerMessage.Split( '\n' ).ShouldNotContain( l => l.StartsWith( "Packages:" ), "A consumer is deprecated as a whole." );
    }

    [Test]
    public async Task package_deprecate_deprecates_every_published_version_but_the_current_one_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "deprecate", "Lib.B", "--days", "30" )).ShouldBeTrue();
            logs.ShouldContain( "Skipping 'v1.0.2': it is the current version of 'X-Libs' and 'Lib.B' is not a tombstone." );
            logs.ShouldContain( "Version tag 'v1.0.1+deprecated' has been created in 'X-Libs'." );
        }
        GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull().ShouldContain( "Packages: Lib.B" );
        // v1.0.0 didn't produce Lib.B.
        GetTagNames( libs ).ShouldNotContain( "v1.0.0+deprecated" );

        // Nothing left to deprecate.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "deprecate", "Lib.B", "--days", "30" )).ShouldBeTrue();
            logs.ShouldContain( "No published version of package 'Lib.B' to deprecate." );
        }
    }

    /// <summary>
    /// "ckli package info" lists the published versions of a package, grouped by the repository that produces it, with
    /// their state. The dead versions are hidden unless "--with-dead-versions".
    /// </summary>
    [Test]
    public async Task package_info_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        var display = world.Stack.Screen;

        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "Lib.B", "--days", "30", "--reason", "Buggy." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "X.Libs", "--immediate" )).ShouldBeTrue();

        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "Lib.B" )).ShouldBeTrue();
        var text = display.ToString();
        text.ShouldContain( "Package 'Lib.B' is produced by 'X-Libs' (" );
        text.ShouldContain( "  v1.0.2 (current version)" );
        text.ShouldContain( "  v1.0.1 deprecated until " );
        text.ShouldContain( ": Buggy." );
        text.ShouldNotContain( "v1.0.0" );

        // X.Libs@1.0.1 is dead: hidden unless asked. Its consumer is listed with --consumers.
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "X.Libs", "-c" )).ShouldBeTrue();
        text = display.ToString();
        text.ShouldNotContain( "v1.0.1" );
        text.ShouldContain( "  v1.0.0" );
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "X.Libs", "--consumers", "--with-dead-versions" )).ShouldBeTrue();
        text = display.ToString();
        text.ShouldContain( "  v1.0.1 dead since " );
        text.ShouldContain( "consumed by X-Consumer/" );

        // A version can be named. An unknown package is an error.
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "Lib.B@1.0.2" )).ShouldBeTrue();
        text = display.ToString();
        text.ShouldContain( "  v1.0.2 (current version)" );
        text.ShouldNotContain( "v1.0.1" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "Nope" )).ShouldBeFalse();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "Lib.B@9.9.9" )).ShouldBeFalse();

        // JSON.
        var context = world.WorldRoot.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "package", "info", "Lib.B@1.0.1", "--json", "-c" )).ShouldBeTrue();
        var data = JsonNode.Parse( context.Screen.ToString()! )!["data"]!;
        data["package"]!.GetValue<string>().ShouldBe( "Lib.B" );
        var producer = data["producers"]!.AsArray().ShouldHaveSingleItem()!;
        producer["repo"]!.GetValue<string>().ShouldBe( "X-Libs" );
        var v = producer["versions"]!.AsArray().ShouldHaveSingleItem()!;
        v["version"]!.GetValue<string>().ShouldBe( "1.0.1" );
        v["state"]!.GetValue<string>().ShouldBe( "deprecated" );
        v["reason"]!.GetValue<string>().ShouldBe( "Buggy." );
        v["current"]!.GetValue<bool>().ShouldBeFalse();
        v["consumers"]!.AsArray().ShouldBeEmpty( "X-Consumer doesn't consume Lib.B." );
    }

    /// <summary>
    /// A package that the World doesn't produce is external: its versions come from the NuGet global cache (and the
    /// World's consumption), with the metadata of their nuspec. Shouldly is restored by this test project.
    /// </summary>
    [Test]
    public async Task package_info_of_an_external_package_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        var display = world.Stack.Screen;

        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "shouldly" )).ShouldBeTrue();
        var text = display.ToString();
        text.ShouldContain( "Package 'Shouldly' is external (the World doesn't produce it)" );
        text.ShouldContain( "(cached)" );

        var context = world.WorldRoot.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "package", "info", "Shouldly", "--json" )).ShouldBeTrue();
        var data = JsonNode.Parse( context.Screen.ToString()! )!["data"]!;
        data["package"]!.GetValue<string>().ShouldBe( "Shouldly" );
        var producer = data["producers"]!.AsArray()[0]!;
        producer["external"]!.GetValue<bool>().ShouldBeTrue();
        producer["versions"]!.AsArray().ShouldAllBe( v => v!["cached"]!.GetValue<bool>() );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "package", "info", "No.Such.Package.Anywhere" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "Use --feeds to look for it on the World's feeds." ) );
        }
    }

    /// <summary>
    /// An immediate deprecation is cleaned at once: the packages leave the feeds and the "+deprecated" tag records
    /// it ("Cleaned:"). Then "ckli version cleanup" has nothing to do.
    /// </summary>
    [Test]
    public async Task an_immediate_deprecation_is_cleaned_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        var feeds = Helper.GetFakeFeedPaths( TestHelper.CKliClonedPath.AppendPart( "SetupAsync" ) );
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.b/1.0.1" ) ).ShouldBeTrue();

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "Lib.B", "--days", "30" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "Deprecation: " ) && l.Contains( " deprecated, expiring on " ) );
            logs.ShouldNotContain( l => l.StartsWith( "Cleanup: " ) );
        }
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.b/1.0.1" ) ).ShouldBeTrue( "Not expired: nothing is cleaned." );
        GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull().ShouldNotContain( "Cleaned:" );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "Lib.B", "--allow-update", "--immediate" )).ShouldBeTrue();
            // The closing summaries: what has been done and what's left to do.
            logs.ShouldContain( l => l.StartsWith( "Deprecation: " ) && l.Contains( " deprecated, already expired: their version tags have been removed." ) );
            // The releases are listed per repository by the summary.
            logs.ShouldContain( l => l.StartsWith( "Deprecation: " ) && l.ReplaceLineEndings( "\n" ).Contains( "\n  X-Libs: v1.0.1 (Lib.B)" ) );
            logs.ShouldContain( "Cleanup: 1 release(s) cleaned." );
            // One line per cleaned release names its packages and the feeds they left.
            logs.ShouldContain( "Cleaned 'X-Libs/v1.0.1': package(s) Lib.B removed from NuGet, Signature-OpenSource." );
        }
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.b/1.0.1" ) ).ShouldBeFalse();
        Directory.Exists( feeds.SignatureOSPath.Combine( "lib.b/1.0.1" ) ).ShouldBeFalse();
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.a/1.0.1" ) ).ShouldBeTrue( "Only Lib.B is deprecated." );
        GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull().ShouldContain( "Cleaned: " );
        GetTagNames( libs ).ShouldContain( "v1.0.1", "The release is not dead: Lib.A is regular." );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "version", "cleanup" )).ShouldBeTrue();
            logs.ShouldContain( "No expired deprecation to clean." );
        }
    }

    /// <summary>
    /// --dry-run displays the whole propagation and changes nothing: no tag is written nor removed, no package
    /// leaves the feeds.
    /// </summary>
    [Test]
    public async Task a_dry_run_displays_the_propagation_and_changes_nothing_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync().ConfigureAwait( false );
        using var _ = testEnv;
        var feeds = Helper.GetFakeFeedPaths( TestHelper.CKliClonedPath.AppendPart( "SetupAsync" ) );
        var libsTags = GetTagNames( libs );
        var consumerTags = GetTagNames( consumer );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "--immediate", "--dry-run" )).ShouldBeTrue();
            logs.ShouldContain( "Would create 'v1.0.1+deprecated' in 'X-Libs' (expired: its version tags would be removed)." );
            logs.ShouldContain( l => l.StartsWith( "Would create '" ) && l.Contains( "+deprecated' in 'X-Consumer'" ), "The propagation reaches the consumer." );
            // The summary groups the releases per repository, counts the package versions that would leave the feeds
            // and lists the published profiles that would be removed.
            var summary = logs.Single( l => l.StartsWith( "Dry run: " ) ).ReplaceLineEndings( "\n" );
            summary.ShouldStartWith( "Dry run: 2 release(s) in 2 repositories would be deprecated, already expired: their version tags would be removed.\n" );
            summary.ShouldContain( "\n  X-Consumer: v0.1.1\n  X-Libs: v1.0.1\n" );
            summary.ShouldContain( "\n  - 12 package version(s) would be removed from NuGet, Signature-OpenSource now.\n" );
            summary.ShouldMatch( @"\n  - 1 published profile\(s\) would be removed: v\d{4}\.\d{1,2}\.\d{1,2}\.\n" );
            summary.ShouldEndWith( "Nothing has been changed." );
            logs.ShouldNotContain( l => l.StartsWith( "Cleanup: " ) );
        }
        GetTagNames( libs ).ShouldBe( libsTags, ignoreOrder: true );
        GetTagNames( consumer ).ShouldBe( consumerTags, ignoreOrder: true );
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.b/1.0.1" ) ).ShouldBeTrue();
    }

    /// <summary>
    /// An immutable feed (Retention="Immutable") keeps the packages: the cleanup records it ("Kept:").
    /// </summary>
    [Test]
    public async Task an_immutable_feed_keeps_the_packages_Async()
    {
        var (testEnv, world, libs, consumer) = await SetupAsync( immutableNuGetOrg: true ).ConfigureAwait( false );
        using var _ = testEnv;
        var feeds = Helper.GetFakeFeedPaths( TestHelper.CKliClonedPath.AppendPart( "SetupAsync" ) );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, libs.Root, "version", "deprecate", "v1.0.1", "-p", "Lib.B", "--immediate" )).ShouldBeTrue();
        Directory.Exists( feeds.NuGetOrgPath.Combine( "lib.b/1.0.1" ) ).ShouldBeTrue( "Immutable." );
        Directory.Exists( feeds.SignatureOSPath.Combine( "lib.b/1.0.1" ) ).ShouldBeFalse();
        var message = GetTagMessage( libs, "v1.0.1+deprecated" ).ShouldNotBeNull();
        message.ShouldContain( "Cleaned: " );
        message.ShouldContain( "Kept: NuGet" );
    }
}
