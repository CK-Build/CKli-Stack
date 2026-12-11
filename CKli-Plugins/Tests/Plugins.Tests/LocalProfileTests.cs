using CK.Core;
using CK.Monitoring;
using CK.Packaging.Abstractions;
using CKli;
using CKli.Build.Plugin.Testing;
using NUnit.Framework;
using Shouldly;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// After every successful build, the Publish plugin writes the local profile of the World in "$Local/LocalProfile.json":
/// the World as it is built on this machine, for the tools that read the profiles (the CK configurator). It is a regular
/// <see cref="PublishedProfile"/> that is never published.
/// </summary>
public class LocalProfileTests
{
    /// <summary>
    /// X-Up is modified: X-Down and X-Sibling consume it and are rebuilt, X-Other is unrelated and is not. The local
    /// profile describes the whole World: the new CI versions of the 3 built ones and the released version of X-Other.
    /// The local feed comes first, then the World's feeds.
    /// </summary>
    [Test]
    public async Task a_build_writes_the_local_profile_of_the_whole_World_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var (rUp, _, _, _) = await CreateWorldAsync( world ).ConfigureAwait( false );
        var path = LocalProfilePath( stack );
        File.Exists( path ).ShouldBeFalse();

        TestHelper.TouchAndCommit( rUp.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();

        var profile = ReadLocalProfile( stack );
        profile.Version.Date.ShouldBe( DateOnly.FromDateTime( DateTime.UtcNow ) );
        profile.Version.ExploratoryName.ToString().ShouldBe( "local" );
        profile.Version.ToString().ShouldEndWith( "-0.local" );
        profile.World.IsDefaultWorld.ShouldBeTrue();

        profile.ProducedPackages.Keys.Order().ShouldBe( ["X.Down", "X.Other", "X.Sibling", "X.Up"] );
        profile.ProducedPackages["X.Up"].Version.IsCI.ShouldBeTrue();
        profile.ProducedPackages["X.Down"].Version.IsCI.ShouldBeTrue();
        profile.ProducedPackages["X.Sibling"].Version.IsCI.ShouldBeTrue();
        profile.ProducedPackages["X.Other"].Version.ToString().ShouldBe( "1.0.0", "X-Other is not built: its released version." );

        profile.Feeds.Select( f => f.Name ).ShouldBe( [StackLayout.LocalFolderName, "NuGet", "Signature-OpenSource"] );
        Path.GetFullPath( profile.Feeds[0].Url ).ShouldBe( Path.GetFullPath( stack.StackRoot.Combine( ".PublicStack/$Local/NuGet" ) ) );
        profile.Feeds[0].SecretKey.ShouldBeNull();

        // A local profile is never published.
        Directory.Exists( stack.StackRoot.Combine( ".PublicStack/Published" ) ).ShouldBeFalse();
    }

    /// <summary>
    /// A "--focus" build from X-Down builds X-Up and X-Down and stops: the local profile is updated with them and keeps
    /// the others at their last build. X-Sibling, out of the focus, has been built against the previous X-Up: this is a
    /// discrepancy that a local profile holds, with a warning.
    /// </summary>
    [Test]
    public async Task a_focused_build_updates_what_it_built_and_keeps_the_others_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var (rUp, rDown, _, rOther) = await CreateWorldAsync( world ).ConfigureAwait( false );

        TestHelper.TouchAndCommit( rUp.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();
        var before = ReadLocalProfile( stack );

        TestHelper.TouchAndCommit( rUp.WorkingFolderPath, branchName: null );
        TestHelper.TouchAndCommit( rOther.WorkingFolderPath, branchName: null );
        using( var logs = GrandOutput.Default!.CreateMemoryCollector( 1000 ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, rDown.Root, "build", "--focus" )).ShouldBeTrue();
            var texts = logs.ExtractCurrentTexts().ToList();
            texts.ShouldContain( t => t.StartsWith( "Stopped after the focused builds ('--focus')" ) );
            var warning = texts.Where( t => t.Contains( "holds 1 discrepancy(ies): repositories built against other versions than the ones it carries" ) )
                               .ShouldHaveSingleItem();
            warning.ShouldContain( "(required by 'X-Sibling')" );
        }
        var after = ReadLocalProfile( stack );
        after.ProducedPackages["X.Up"].Version.ShouldBeGreaterThan( before.ProducedPackages["X.Up"].Version );
        after.ProducedPackages["X.Down"].Version.ShouldBeGreaterThan( before.ProducedPackages["X.Down"].Version );
        after.ProducedPackages["X.Sibling"].Version.ShouldBe( before.ProducedPackages["X.Sibling"].Version, "Out of the focus." );
        after.ProducedPackages["X.Other"].Version.ShouldBe( before.ProducedPackages["X.Other"].Version, "Out of the focus." );
    }

    /// <summary>
    /// A failed build doesn't touch the local profile: it still describes the last successful build. The next
    /// successful build updates it.
    /// </summary>
    [Test]
    public async Task a_failed_build_leaves_the_local_profile_as_it_is_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var (rUp, _, rSibling, _) = await CreateWorldAsync( world ).ConfigureAwait( false );

        TestHelper.TouchAndCommit( rUp.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();
        var path = LocalProfilePath( stack );
        var content = File.ReadAllBytes( path );

        TestHelper.TouchAndCommit( rUp.WorkingFolderPath, branchName: null );
        rSibling.FailBuild = true;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeFalse();
        File.ReadAllBytes( path ).ShouldBe( content );

        rSibling.FailBuild = false;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();
        var profile = PublishedProfile.Parse( File.ReadAllBytes( path ) );
        profile.ProducedPackages["X.Up"].Version.ShouldBeGreaterThan( PublishedProfile.Parse( content ).ProducedPackages["X.Up"].Version );
    }

    static async Task<(FakeBuildRepo Up, FakeBuildRepo Down, FakeBuildRepo Sibling, FakeBuildRepo Other)> CreateWorldAsync( FakeBuildWorld world )
    {
        var rUp = await world.CreateRepoAsync( "X-Up", "v1.0.0" ).ConfigureAwait( false );
        var rDown = await world.CreateRepoAsync( "X-Down", "v1.0.0", references: [rUp] ).ConfigureAwait( false );
        var rSibling = await world.CreateRepoAsync( "X-Sibling", "v1.0.0", references: [rUp] ).ConfigureAwait( false );
        var rOther = await world.CreateRepoAsync( "X-Other", "v1.0.0" ).ConfigureAwait( false );
        return (rUp, rDown, rSibling, rOther);
    }

    static NormalizedPath LocalProfilePath( FakeBuildStack stack ) => stack.StackRoot.Combine( ".PublicStack/$Local/LocalProfile.json" );

    static PublishedProfile ReadLocalProfile( FakeBuildStack stack ) => PublishedProfile.Parse( File.ReadAllBytes( LocalProfilePath( stack ) ) );
}
