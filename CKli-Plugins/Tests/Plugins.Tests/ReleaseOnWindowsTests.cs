using CK.Core;
using CKli;
using CKli.Core;
using LibGit2Sharp;
using NUnit.Framework;
using Shouldly;
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// &lt;Build ReleaseOnWindows="true" /&gt;: outside Windows, no command produces a version that is built in
/// Release (a stable, a "romeo" to "zulu" prerelease or an exploratory one). These tests use the fake build
/// harness only (<see cref="CKliBuildPluginTestHelperExtensions.CKliCreateFakeBuildTestEnvAsync"/>): a
/// refusal happens before the builder is reached.
/// <para>
/// The expectations depend on the system that runs the tests: on Windows the attribute refuses nothing, the
/// very same commands succeed.
/// </para>
/// </summary>
public class ReleaseOnWindowsTests
{
    // Outside Windows the attribute refuses what is built in Release. On Windows it changes nothing.
    static readonly bool _refused = !OperatingSystem.IsWindows();

    static Action<IActivityMonitor, NormalizedPath, XElement> Flag( string value ) => ( m, stackPath, plugins ) =>
    {
        Helper.ConfigureFakeFeeds( m, stackPath, plugins );
        plugins.Element( "Build" ).ShouldNotBeNull().SetAttributeValue( "ReleaseOnWindows", value );
    };

    // Outside Windows the command fails and says why. On Windows it succeeds.
    static async Task ShouldBeRefusedAsync( CKliEnv where, params string[] args )
    {
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, where, args )).ShouldBe( !_refused );
            if( _refused )
            {
                logs.ShouldContain( t => t.Contains( "ReleaseOnWindows" ) && t.Contains( "must be built on Windows" ) );
            }
        }
    }

    // A repository with one unbuilt commit on "dev/stable": a regular build produces v0.3.4.
    static async Task<FakeBuildRepo> CreateRepoWithChangeAsync( FakeBuildTestEnv testEnv, Action<IActivityMonitor, NormalizedPath, XElement> configure )
    {
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: configure ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Core", "v0.3.3" ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "branch", "switch", "dev/stable", "-c" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, "dev/stable" );
        return repo;
    }

    // v1.0.0 and v1.0.1 are published (this is RebuildTests' setup).
    static async Task<FakeBuildRepo> CreatePublishedV101Async( FakeBuildWorld world )
    {
        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        // "git branch dev/stable" fails when it already exists: the error is ignored on purpose.
        await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "exec", "git", "branch", "dev/stable" );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: "dev/stable" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        return rCore;
    }

    static string BranchTip( FakeBuildRepo repo, string branchName )
    {
        using var git = new Repository( repo.WorkingFolderPath );
        return git.Branches[branchName].ShouldNotBeNull().Tip.Sha;
    }

    /// <summary>
    /// A regular build integrates the "dev/" branch into its base branch before it builds: the refusal comes
    /// before, and a "--dry-run" reports it.
    /// </summary>
    [Test]
    public async Task regular_build_on_stable_is_refused_before_anything_moves_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Flag( "true" ) ).ConfigureAwait( false );
        var stableTip = BranchTip( repo, "stable" );

        await ShouldBeRefusedAsync( repo.Root, "build", "--regular", "--dry-run" ).ConfigureAwait( false );
        await ShouldBeRefusedAsync( repo.Root, "build", "--regular" ).ConfigureAwait( false );

        if( _refused )
        {
            using var git = new Repository( repo.WorkingFolderPath );
            git.Branches["dev/stable"].ShouldNotBeNull();
            git.Branches["stable"].Tip.Sha.ShouldBe( stableTip );
            git.Tags.ShouldNotContain( t => t.FriendlyName.Contains( "0.3.4" ) );
        }
    }

    /// <summary>
    /// A CI version is built in Debug: it is built anywhere.
    /// </summary>
    [Test]
    public async Task CI_build_is_allowed_everywhere_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Flag( "true" ) ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeTrue();
    }

    /// <summary>
    /// A CI publication sends CI versions only. The published upstream that it doesn't build keeps its released
    /// version: it is not sent, so it is not checked.
    /// </summary>
    [Test]
    public async Task CI_publication_is_allowed_everywhere_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Flag( "true" ) ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );
        var rApp = await world.CreateRepoAsync( "X-App", "v0.1.0", references: [rCore] ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rApp.Root, "branch", "switch", "dev/stable", "-c" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( rApp.WorkingFolderPath, "dev/stable" );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, rApp.Root, "publish" )).ShouldBeTrue();
    }

    /// <summary>
    /// A prerelease below "romeo" is built in Debug: its regular version is built anywhere.
    /// </summary>
    [Test]
    public async Task regular_build_of_a_low_prerelease_is_allowed_everywhere_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Flag( "true" ) ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "branch", "open", "juliet" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: null );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build", "--regular" )).ShouldBeTrue();

        using var git = new Repository( repo.WorkingFolderPath );
        git.Tags.ShouldContain( t => t.FriendlyName.Contains( "juliet" ) );
    }

    /// <summary>
    /// An exploratory version is built in Release, like a stable one.
    /// </summary>
    [Test]
    public async Task regular_build_on_an_explo_branch_is_refused_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Flag( "true" ) ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "branch", "open", "explo/try", "--parent", "stable" )).ShouldBeTrue();
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: null );

        await ShouldBeRefusedAsync( repo.Root, "build", "--regular" ).ConfigureAwait( false );
    }

    /// <summary>
    /// A fix produces stable versions. Before it is built, a fix target is checked out and may be committed (its
    /// updated dependencies, an empty commit): the refusal comes before the first target.
    /// </summary>
    [Test]
    public async Task fix_build_is_refused_before_anything_moves_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );

        // The releases exist before the attribute is set. The "feat:" commit gives a v1.1.0: v1.0 leaves the
        // hot zone and can be fixed.
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: null, commitMessage: "feat: some feature." );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, rCore.Root, "fix", "start", "v1.0" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "ReleaseOnWindows", "true" )).ShouldBeTrue();
        var fixTip = BranchTip( rCore, "fix/v1.0" );
        // The developer is elsewhere: building a target starts by checking out its "fix/" branch.
        using( var git = new Repository( rCore.WorkingFolderPath ) )
        {
            Commands.Checkout( git, git.Branches["stable"].ShouldNotBeNull() );
        }

        await ShouldBeRefusedAsync( rCore.Root, "fix", "build" ).ConfigureAwait( false );

        if( _refused )
        {
            using var git = new Repository( rCore.WorkingFolderPath );
            git.Head.FriendlyName.ShouldBe( "stable" );
            git.Branches["fix/v1.0"].ShouldNotBeNull().Tip.Sha.ShouldBe( fixTip );
        }
    }

    /// <summary>
    /// "rebuild old" tags a release that cannot be rebuilt with "+invalid" and the next push shares that tag: a
    /// refusal must not look like a failed build.
    /// </summary>
    [Test]
    public async Task rebuild_old_is_refused_without_invalid_tags_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var rCore = await CreatePublishedV101Async( world ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "ReleaseOnWindows", "true" )).ShouldBeTrue();

        await ShouldBeRefusedAsync( rCore.Root, "maintenance", "rebuild", "old" ).ConfigureAwait( false );

        if( _refused )
        {
            File.Exists( rCore.WorkingFolderPath.Combine( ".git/CKLI_DEFERRED_PUSH" ) ).ShouldBeFalse();
            using var git = new Repository( rCore.WorkingFolderPath );
            git.Tags.ShouldNotContain( t => t.FriendlyName.EndsWith( "+invalid" ) );
        }
    }

    /// <summary>
    /// "rebuild version" goes straight to the core build, as "ckli issue --fix" does when it rebuilds version
    /// tags: the core build refuses.
    /// </summary>
    [Test]
    public async Task rebuild_version_is_refused_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var rCore = await CreatePublishedV101Async( world ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "plugin", "set", "ReleaseOnWindows", "true" )).ShouldBeTrue();

        await ShouldBeRefusedAsync( rCore.Root, "maintenance", "rebuild", "version", "v1.0.0" ).ConfigureAwait( false );
    }

    /// <summary>
    /// A release that has been built before the attribute was set is still local: a publication that has
    /// nothing to build never reaches the core build, and must not send it.
    /// </summary>
    [Test]
    public async Task publication_of_a_release_built_before_the_flag_is_refused_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var worldRoot = repo.World.WorldRoot;

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build", "--regular" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, worldRoot, "plugin", "set", "ReleaseOnWindows", "true" )).ShouldBeTrue();

        await ShouldBeRefusedAsync( worldRoot, "publish", "--regular" ).ConfigureAwait( false );
    }

    /// <summary>
    /// The tests of a release run by building it again without producing any package: this is not concerned.
    /// </summary>
    [Test]
    public async Task tests_of_a_release_still_run_everywhere_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Flag( "true" ) ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Core", "v1.0.0" ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build", "--with-tests", "--force-tests" )).ShouldBeTrue();

        repo.TestRunCount.ShouldBeGreaterThan( 0 );
    }

    /// <summary>
    /// "false" written explicitly is the default.
    /// </summary>
    [Test]
    public async Task explicit_false_refuses_nothing_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Flag( "false" ) ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build", "--regular" )).ShouldBeTrue();
    }

    /// <summary>
    /// A World definition file can be edited by hand. A value that is neither "true" nor "false" must not
    /// switch the protection off silently: every build fails, on every system. The World keeps its plugins,
    /// so "ckli plugin set" can fix the value.
    /// </summary>
    [Test]
    public async Task invalid_value_fails_every_build_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Flag( "yes" ) ).ConfigureAwait( false );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeFalse();
            logs.ShouldContain( t => t.Contains( "ReleaseOnWindows" ) && t.Contains( "'yes'" ) );
        }

        // "ckli plugin info" doesn't describe it as the default.
        var display = repo.World.Stack.Screen;
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.World.WorldRoot, "plugin", "info", "--skip-pull-stack" )).ShouldBeTrue();
        display.ToString().ShouldContain( "is 'yes': this is invalid" );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.World.WorldRoot, "plugin", "set", "ReleaseOnWindows", "true" )).ShouldBeTrue();
    }

    /// <summary>
    /// With "--json" the refusal is in the document: it reports the failure, its messages say why, and the
    /// roadmap that is refused is still in its data.
    /// </summary>
    [Test]
    public async Task regular_build_refusal_is_in_the_json_document_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var repo = await CreateRepoWithChangeAsync( testEnv, Flag( "true" ) ).ConfigureAwait( false );

        var context = repo.Root.SetScreen( new JsonScreen() );
        // The CLI registers a ScreenLogger on its monitor (Program.cs): it is what brings the errors to the screen.
        var screenLogger = TestHelper.Monitor.Output.RegisterClient( new ScreenLogger( TestHelper.Monitor, context.Screen, null ) );
        try
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "build", "--regular", "--dry-run", "--json" )).ShouldBe( !_refused );
        }
        finally
        {
            TestHelper.Monitor.Output.UnregisterClient( screenLogger );
        }

        var doc = JsonNode.Parse( context.Screen.ToString() )!;
        doc["success"]!.GetValue<bool>().ShouldBe( !_refused );
        doc["data"]!["roadmap"].ShouldNotBeNull();
        if( _refused )
        {
            doc["messages"]!.ToJsonString().ShouldContain( "must be built on Windows" );
        }
    }
}
