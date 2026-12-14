using CK.Core;
using CK.Packaging.Abstractions;
using CKli;
using CKli.Core;
using CKli.Publish.Plugin;
using NUnit.Framework;
using Shouldly;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The upstream profiles: "deps update" records the profile of each World Reference it aligned on
/// (&lt;Reference&gt;&lt;Profile /&gt;&lt;/Reference&gt;), the regular builds check before any build that the World still
/// consumes what it produces, and a publication names it in its <see cref="PublishedProfile.Upstreams"/>.
/// </summary>
public class UpstreamProfilesTests
{
    /// <summary>
    /// The referenced Stack "Ref" publishes "R.Lib" 1.0.2; the "Test" Stack's "X-App" consumes "R.Lib" 1.0.1 and
    /// references "Ref".
    /// </summary>
    static async Task<(FakeBuildStack Ref, FakeBuildStack Stack, FakeBuildRepo App, PublishedProfile RefProfile)> ArrangeAsync( FakeBuildTestEnv testEnv )
    {
        var refStack = await testEnv.CreateStackAsync( "Ref", Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var rLib = await refStack.DefaultWorld.CreateRepoAsync( "R-Lib", "v1.0.1" ).ConfigureAwait( false );
        TestHelper.TouchAndCommit( rLib.WorkingFolderPath, branchName: null );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, refStack.DefaultWorld.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        var refProfile = PublishedProfiles( refStack ).First();
        refProfile.ProducedPackages["R.Lib"].Version.ToString().ShouldBe( "1.0.2" );

        var stack = await testEnv.CreateStackAsync( "Test", Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var rApp = await stack.DefaultWorld.CreateRepoAsync( "X-App", "v0.1.0" ).ConfigureAwait( false );
        using( var e = rApp.CreateEditor() )
        {
            e.AddOrUpdateReference( rApp.DefaultProjectName, "R.Lib", SVersion.Parse( "1.0.1" ) );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, stack.DefaultWorld.WorldRoot, "world", "reference", "set", refStack.Remotes.StackUri.ToString() )).ShouldBeTrue();
        return (refStack, stack, rApp, refProfile);
    }

    [Test]
    public async Task deps_update_records_the_profile_and_the_publication_names_it_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        // A --dry-run records nothing.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all", "--dry-run" )).ShouldBeTrue();
        RecordedProfiles( stack ).ShouldBeEmpty();

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
        RecordedProfiles( stack ).ShouldBe( [$"""<Profile Version="{refProfile.Version}" />"""] );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        var published = PublishedProfiles( stack ).First();
        published.DirectDependencies.ShouldContain( p => p.ToString() == "R.Lib@1.0.2" );
        var upstream = published.Upstreams.ShouldHaveSingleItem();
        upstream.StackUrl.ShouldBe( refProfile.StackUrl );
        upstream.World.ShouldBe( refProfile.World );
        upstream.Version.ShouldBe( refProfile.Version );
    }

    [Test]
    public async Task a_mixed_upstream_refuses_a_regular_build_before_any_build_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();

        // The reference is moved back by hand on "dev/stable": the World no more consumes what the recorded profile produces.
        using( var e = rApp.CreateEditor() )
        {
            e.AddOrUpdateReference( rApp.DefaultProjectName, "R.Lib", SVersion.Parse( "1.0.1" ), branchName: "dev/stable" );
        }
        var refs = GetRefs( rApp );
        foreach( var command in new[] { new[] { "build", "--regular" }, ["publish", "--regular", "--dry-run"], ["publish", "--regular"] } )
        {
            using( TestHelper.Monitor.CollectTexts( out var logs ) )
            {
                (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, command )).ShouldBeFalse();
                logs.ShouldContain( l => l.Contains( "doesn't consume what its recorded profile" )
                                         && l.Contains( "a mixed upstream" )
                                         && l.Contains( "'X-App' consumes 'R.Lib@1.0.1'" )
                                         && l.Contains( "produces '1.0.2'" ) );
            }
        }
        // Nothing has been built: "dev/stable" has not been integrated, no version tag.
        GetRefs( rApp ).ShouldBe( refs );

        // A CI build doesn't check.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();
    }

    [Test]
    public async Task a_CI_publication_with_a_mixed_upstream_warns_and_names_no_upstream_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
        using( var e = rApp.CreateEditor() )
        {
            e.AddOrUpdateReference( rApp.DefaultProjectName, "R.Lib", SVersion.Parse( "1.0.1" ), branchName: "dev/stable" );
        }
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish" )).ShouldBeTrue();
            logs.ShouldContain( l => l.Contains( "a mixed upstream" ) && l.Contains( "will not name this reference as an upstream" ) );
        }
        PublishedProfiles( stack ).First().Upstreams.ShouldBeEmpty();
    }

    [Test]
    public async Task closing_a_branch_removes_its_recorded_profiles_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rApp.Root, "branch", "open", "alpha" )).ShouldBeTrue();
        // "Ref" has no "alpha" branch: the alpha record is its root profile (the parent fallback).
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all", "--branch", "alpha" )).ShouldBeTrue();
        RecordedProfiles( stack ).ShouldBe( [$"""<Profile Version="{refProfile.Version}" />""",
                                             $"""<Profile Branch="alpha" Version="{refProfile.Version}" />"""] );

        // "branch discard" is a [World] command: it can be run from a repository folder.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rApp.Root, "branch", "discard", "alpha" )).ShouldBeTrue();
        RecordedProfiles( stack ).ShouldBe( [$"""<Profile Version="{refProfile.Version}" />"""] );
    }

    static string CKonf( string world, string version ) => $$"""
        {
          // The catalog of the solution.
          "$configurator": { "World": "{{world}}", "Version": "{{version}}" },
          "Domain": "X"
        }
        """;

    /// <summary>
    /// A root "ckonf.jsonc" whose "$configurator" names a World Reference: "deps update" writes the profile chosen for
    /// it (only the Version string changes, the comments stay), a second run changes nothing, a key naming another
    /// World is left alone (a "ckonf.json" that is not rewritten keeps its name), and a regular build refuses a Version
    /// that differs from the recorded profile.
    /// </summary>
    [Test]
    public async Task deps_update_writes_the_configurator_Version_and_a_regular_build_checks_it_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var refUrl = refStack.Remotes.StackUri.ToString().TrimEnd( '/' );
        var rOther = await world.CreateRepoAsync( "X-Other", "v0.1.0" ).ConfigureAwait( false );

        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, branchName: null, fileName: "ckonf.jsonc", fileContent: _ => CKonf( refUrl + ".git", "2020.1.1" ) );
        TestHelper.TouchAndCommit( rOther.WorkingFolderPath, branchName: null, fileName: "ckonf.json", fileContent: _ => CKonf( "https://github.com/Some/Other-Stack", "2020.1.1" ) );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
        CKonfOf( rApp, "dev/stable", "ckonf.jsonc" ).ShouldBe( CKonf( refUrl + ".git", refProfile.Version.ToString() ) );
        CKonfOf( rOther, "dev/stable", "ckonf.json" ).ShouldBe( CKonf( "https://github.com/Some/Other-Stack", "2020.1.1" ), "Another World is left alone." );
        CKonfOf( rOther, "dev/stable", "ckonf.jsonc" ).ShouldBeNull( "Only a writer moves the file." );

        var refs = GetRefs( rApp );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
        GetRefs( rApp ).ShouldBe( refs, "Nothing to change: no commit." );

        // The Version is changed by hand: a regular build refuses it, a CI build doesn't check.
        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, branchName: "dev/stable", fileName: "ckonf.jsonc", fileContent: _ => CKonf( refUrl, "2020.1.1" ) );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( $"doesn't name the recorded profile 'v{refProfile.Version}'" )
                                     && l.Contains( "'X-App/ckonf.jsonc' names '2020.1.1'." ) );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build" )).ShouldBeTrue();
    }

    /// <summary>
    /// A root "ckonf.json", the former name of "ckonf.jsonc", is read as a fallback: "deps update" rewrites it as a
    /// "ckonf.jsonc" (a writer moves the file) in the commit of the package versions, and a regular build reads it there.
    /// </summary>
    [Test]
    public async Task deps_update_moves_a_ckonf_json_to_ckonf_jsonc_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var refUrl = refStack.Remotes.StackUri.ToString().TrimEnd( '/' );

        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, branchName: null, fileName: "ckonf.json", fileContent: _ => CKonf( refUrl, "2020.1.1" ) );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeTrue();
            logs.ShouldContain( $"'X-App/ckonf.json': \"$configurator\" Version '{refProfile.Version}' (was '2020.1.1')." );
        }
        CKonfOf( rApp, "dev/stable", "ckonf.jsonc" ).ShouldBe( CKonf( refUrl, refProfile.Version.ToString() ) );
        CKonfOf( rApp, "dev/stable", "ckonf.json" ).ShouldBeNull( "The writer moves the file." );
        File.Exists( rApp.WorkingFolderPath.AppendPart( "ckonf.json" ) ).ShouldBeFalse();
        using( var e = rApp.CreateEditor() )
        {
            var tip = e.GitRepository.Repository.Branches["dev/stable"].Tip;
            tip.Parents.Single()["ckonf.json"].ShouldNotBeNull( "The package versions and the move are in the same commit." );
        }

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular" )).ShouldBeTrue();
    }

    /// <summary>
    /// A repository that has both a "ckonf.jsonc" and a "ckonf.json": which one is right is unknown, "deps update" and
    /// a regular build refuse it.
    /// </summary>
    [Test]
    public async Task a_repository_with_both_ckonf_files_is_refused_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var (refStack, stack, rApp, refProfile) = await ArrangeAsync( testEnv ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var refUrl = refStack.Remotes.StackUri.ToString().TrimEnd( '/' );

        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, branchName: null, fileName: "ckonf.jsonc", fileContent: _ => CKonf( refUrl, "2020.1.1" ) );
        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, branchName: null, fileName: "ckonf.json", fileContent: _ => CKonf( refUrl, "2020.1.1" ) );
        var refs = GetRefs( rApp );

        const string error = "Repository 'X-App': Both 'ckonf.jsonc' and 'ckonf.json' exist: which one is right is unknown.";
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "deps", "update", "--all" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( error ) );
        }
        GetRefs( rApp ).ShouldBe( refs, "Nothing is written." );
        RecordedProfiles( stack ).ShouldBeEmpty();

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( error ) );
        }
    }

    static string? CKonfOf( FakeBuildRepo r, string branch, string fileName )
    {
        using var e = r.CreateEditor();
        return (e.GitRepository.Repository.Branches[branch]?.Tip[fileName]?.Target as LibGit2Sharp.Blob)?.GetContentText();
    }

    static List<PublishedProfile> PublishedProfiles( FakeBuildStack stack )
    {
        var folder = stack.StackRoot.AppendPart( StackRepository.PublicStackName ).AppendPart( "Published" );
        return new PublishedFolder( folder ).Profiles.ToList();
    }

    // The "Test" Stack's World definition file.
    static List<string> RecordedProfiles( FakeBuildStack stack )
    {
        var file = stack.StackRoot.AppendPart( StackRepository.PublicStackName ).AppendPart( "Test.xml" );
        return XDocument.Load( file ).Root!.Descendants( CKli.Core.XNames.Reference )
                                            .Elements( CKli.Core.XNames.Profile )
                                            .Select( e => e.ToString() )
                                            .ToList();
    }

    static Dictionary<string, string> GetRefs( FakeBuildRepo r )
    {
        using var e = r.CreateEditor();
        return e.GitRepository.Repository.Refs.ToDictionary( x => x.CanonicalName, x => x.TargetIdentifier );
    }
}
