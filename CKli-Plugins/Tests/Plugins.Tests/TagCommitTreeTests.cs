using CK.Core;
using CKli;
using CKli.Core;
using LibGit2Sharp;
using NUnit.Framework;
using Shouldly;
using System;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The walk of a <see cref="CKli.VersionTag.Plugin.TagCommitTree"/>. These tests use the fake build harness
/// (<see cref="CKliBuildPluginTestHelperExtensions.CKliCreateFakeBuildTestEnvAsync"/>) and shape the history directly.
/// </summary>
public class TagCommitTreeTests
{
    /// <summary>
    /// A merge whose parents are the LastStable and one of its children that bears a hot version (a branch that merged
    /// "stable" and "dev/stable" separately, CK-AppIdentity-Transport, 2026-11-14): both are met at the same level of
    /// the walk, the LastStable first. It is not the last entry of the tree's content, and doesn't have to be.
    /// </summary>
    [Test]
    public async Task the_LastStable_and_a_hot_version_at_the_same_level_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var display = stack.Screen;

        var repo = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        using( var e = repo.CreateEditor() )
        {
            var git = e.GitRepository.Repository;
            var signature = new Signature( "Test", "test@test.org", DateTimeOffset.Now );
            var initialTag = git.Tags["v1.0.0"].ShouldNotBeNull();
            var lastStable = (Commit)initialTag.PeeledTarget;
            git.Branches["dev/stable"].Tip.Sha.ShouldBe( lastStable.Sha );
            // A child of the LastStable that bears a CI version.
            var child = git.ObjectDatabase.CreateCommit( signature, signature, "A CI build.", lastStable.Tree, [lastStable], prettifyMessage: true );
            git.Tags.Add( "v1.0.1--ci.1", child, signature, initialTag.Annotation.Message );
            // The tip merges the LastStable (first parent) and its child.
            var merge = git.ObjectDatabase.CreateCommit( signature, signature, "Merged.", lastStable.Tree, [lastStable, child], prettifyMessage: true );
            git.Refs.UpdateTarget( git.Branches["dev/stable"].Reference, merge.Id, null );
        }

        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--dry-run" )).ShouldBeTrue();
        display.ToString().ShouldBe( """
            - ?  X-Core v1.0.0
            There is nothing to build across the 1 repositories and nothing to publish.
            (Use '--ci.0' to build a CI version from the repository that already carries a released version.)
            (1 repository that is not built has never been tested: use '--with-tests' to test it.)
            ❰✓❱

            """ );
    }

    /// <summary>
    /// Two branches that don't contain each other: "explo/uc" starts at the branch fake "v2.0.0+fake" and "explo/linux"
    /// has released "v2.0.0-0.linux" from its own commits (CK-TypeScript, 2026-12-02: "v4.0.0+fake" on "explo/uc" and
    /// "v4.0.0-0.linux" on "explo/linux"). The versions that a branch fake declares are ignored from a tip that
    /// contains this fake only: "explo/linux" doesn't contain it, so its "v2.0.0-0.linux" counts and its next release
    /// follows it instead of being a successor of the LastStable, below its own published version.
    /// </summary>
    [Test]
    public async Task a_version_with_the_numbers_of_a_branch_fake_the_tip_does_not_contain_counts_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var display = stack.Screen;

        var repo = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "branch", "open", "explo/uc", "--parent", "stable", "--link", "Full" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "branch", "open", "explo/linux", "--parent", "stable", "--link", "Full" )).ShouldBeTrue();
        using( var e = repo.CreateEditor() )
        {
            var git = e.GitRepository.Repository;
            var signature = new Signature( "Test", "test@test.org", DateTimeOffset.Now );
            var initialTag = git.Tags["v1.0.0"].ShouldNotBeNull();
            // "explo/uc" starts at v2.0.0: a branch fake, on a commit of its own that no root branch contains.
            // Its "dev/explo/uc" had nothing of its own: opening "explo/linux" deleted it, the fake's commit recreates it.
            var uc = git.Branches["explo/uc"].ShouldNotBeNull();
            var fake = git.ObjectDatabase.CreateCommit( signature, signature, "Empty commit carrying the 'v2.0.0+fake' version tag.", uc.Tip.Tree, [uc.Tip], prettifyMessage: true );
            git.Tags.Add( "v2.0.0+fake", fake, signature, "Branch: explo/uc\nDevBranch: dev/explo/uc\n" );
            git.Branches.Add( "dev/explo/uc", fake );
            // "explo/linux" has released a version with the same numbers, from its own commits.
            var linux = git.Branches["dev/explo/linux"].ShouldNotBeNull();
            var released = git.ObjectDatabase.CreateCommit( signature, signature, "A release of explo/linux.", linux.Tip.Tree, [linux.Tip], prettifyMessage: true );
            git.Tags.Add( "v2.0.0-0.linux", released, signature, initialTag.Annotation.Message );
            git.Refs.UpdateTarget( linux.Reference, released.Id, null );
        }
        // A code change on each branch: both have a version to build.
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: "dev/explo/uc" );
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: "dev/explo/linux" );

        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular", "--dry-run", "--branch", "explo/uc" )).ShouldBeTrue();
        // explo/uc contains its fake: its version is the one of the fake.
        display.ToString().ShouldContain( "X-Core v2.0.0+fake → ⏚/v2.0.0-0.uc (FakeVersion, CodeChange)" );

        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular", "--dry-run", "--branch", "explo/linux" )).ShouldBeTrue();
        // explo/linux doesn't contain the fake of explo/uc: its v2.0.0-0.linux counts, the next release follows it.
        display.ToString().ShouldContain( "⏚/v2.0.0-0.linux.1 (" );
    }
}
