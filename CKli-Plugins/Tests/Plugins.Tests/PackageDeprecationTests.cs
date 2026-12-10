using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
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
    static async Task<(FakeBuildTestEnv Env, FakeBuildWorld World, FakeBuildRepo Libs, FakeBuildRepo Consumer)> SetupAsync()
    {
        var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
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
}
