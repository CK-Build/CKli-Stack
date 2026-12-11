using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.Threading.Tasks;
using System.Xml.Linq;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// "ckli branch open" and "ckli branch close" both write the BranchModel configuration back: what they write
/// must be what the BranchNamespace constructor reads. A configuration that cannot be parsed is not a bad
/// display, it is a World that no longer opens at all (the BranchModel plugin throws while being instantiated).
/// </summary>
public class BranchOpenCloseTests
{
    /// <summary>
    /// The link type is optional and defaults to Full. BranchLinkType.None is "not specified": back when the
    /// main line was a single string, it had no code string there, so writing it produced "stable  romeo" -
    /// an unparsable configuration that made every subsequent command fail while instantiating the plugin.
    /// </summary>
    [Test]
    public async Task branch_open_without_link_defaults_to_Full_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var r = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, r.Root, "branch", "open", "romeo" )).ShouldBeTrue();

        BranchModel( stack ).ShouldBe( """
            <BranchModel Root="stable">
              <Prerelease Name="romeo" Link="Full" />
            </BranchModel>
            """ );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, r.Root, "status" )).ShouldBeTrue( "The configuration round trips: the World still opens." );
    }

    /// <summary>
    /// The other half of the default: opening an already opened branch without specifying the link type keeps
    /// the link type it has - it doesn't reset it to Full.
    /// </summary>
    [Test]
    public async Task branch_open_without_link_keeps_the_link_of_an_opened_branch_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var r = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, r.Root, "branch", "open", "romeo", "--link", "Manual" )).ShouldBeTrue();
        var opened = """
            <BranchModel Root="stable">
              <Prerelease Name="romeo" Link="Manual" />
            </BranchModel>
            """;
        BranchModel( stack ).ShouldBe( opened );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, r.Root, "branch", "open", "romeo" )).ShouldBeTrue();
        BranchModel( stack ).ShouldBe( opened );
    }

    /// <summary>
    /// The parent of an "explo/" branch defaults to the currently checked out branch: a "dev/" branch stands for its
    /// base branch ("dev/stable" is "stable"), it is not rejected as "not an opened branch".
    /// </summary>
    [Test]
    public async Task branch_open_explo_from_a_dev_branch_uses_its_base_as_the_parent_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var r = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        using( var git = new LibGit2Sharp.Repository( r.WorkingFolderPath ) )
        {
            var dev = git.Branches["dev/stable"] ?? git.Branches.Add( "dev/stable", git.Branches["stable"].Tip );
            LibGit2Sharp.Commands.Checkout( git, dev );
        }
        TestHelper.TouchAndCommit( r.WorkingFolderPath, branchName: null, fileName: "OnDev.txt", fileContent: _ => "Work in progress." );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, r.Root, "branch", "open", "explo/spike" )).ShouldBeTrue();

        BranchModel( stack ).ShouldBe( """
            <BranchModel Root="stable">
              <Explo Name="explo/spike" Link="Full" Parent="stable" />
            </BranchModel>
            """ );
    }

    /// <summary>
    /// A branch is closed by integrating it in the "dev/" branch of its closest OPEN PARENT branch: the parent's base
    /// branch only moves when its "dev/" branch is integrated. The closest existing branch is looked for from the
    /// parent: from the branch being closed, which exists, it would answer the branch itself.
    /// </summary>
    [Test]
    public async Task branch_close_integrates_the_branch_in_its_parent_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var r = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "open", "romeo", "--link", "Full" )).ShouldBeTrue();
        // The work done on the opened branch is what the close integrates in "dev/stable".
        TestHelper.TouchAndCommit( r.WorkingFolderPath, branchName: null, fileName: "OnRomeo.txt", fileContent: _ => "Done on romeo." );
        string stableTip;
        using( var e = r.CreateEditor() )
        {
            stableTip = e.GitRepository.Repository.Branches["stable"].Tip.Sha;
        }

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "close", "romeo" )).ShouldBeTrue();

        BranchModel( stack ).ShouldBe( """<BranchModel Root="stable" />""" );
        using( var e = r.CreateEditor() )
        {
            var branches = e.GitRepository.Repository.Branches;
            branches["romeo"].ShouldBeNull( "The closed branch has been deleted." );
            branches["dev/romeo"].ShouldBeNull( "...and so has its \"dev/\" branch." );
            var devStable = branches["dev/stable"];
            devStable.ShouldNotBeNull();
            devStable.Tip.Tree["OnRomeo.txt"].ShouldNotBeNull( "The work has been integrated in 'dev/stable'." );
            branches["stable"].Tip.Sha.ShouldBe( stableTip, "The base branch only moves when 'dev/stable' is integrated." );
            e.GitRepository.Repository.Head.FriendlyName.ShouldNotBe( "romeo", "The repository is no more on the closed branch." );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "status" )).ShouldBeTrue( "The World still opens." );
    }

    /// <summary>
    /// Removing a branch is idempotent: closing or discarding a branch that is not in the branch model (any more)
    /// succeeds with nothing to do. A name that can't be a branch name is still an error.
    /// </summary>
    [Test]
    public async Task closing_or_discarding_a_branch_that_is_not_opened_succeeds_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "close", "romeo" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "Branch 'romeo' is not in the branch model: nothing to close." )
                                     && l.EndsWith( "Opened branches are 'stable'." ) );
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "discard", "explo/nope" )).ShouldBeTrue();
            logs.ShouldContain( l => l.StartsWith( "Branch 'explo/nope' is not in the branch model: nothing to discard." )
                                     && l.EndsWith( "Opened branches are 'stable'." ) );
        }
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "discard", "romoe" )).ShouldBeFalse();
            logs.ShouldContain( l => l.StartsWith( "Invalid branch name 'romoe'." ) );
        }
        BranchModel( stack ).ShouldBe( """<BranchModel Root="stable" />""" );
    }

    internal static string? BranchModel( FakeBuildStack stack )
    {
        var root = XDocument.Load( stack.StackRoot.AppendPart( StackRepository.PublicStackName ).AppendPart( "Test.xml" ) ).Root!;
        return root.Element( "Plugins" )?.Element( "BranchModel" )?.ToString();
    }
}
