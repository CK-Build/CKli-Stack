using CK.Core;
using CKli;
using NUnit.Framework;
using Shouldly;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The "project retire" command: turns packable projects into tombstones. The repositories are arranged with the
/// fake build harness (the command itself never builds): Lib.C &lt;- Lib.A &lt;- Lib.B, and Tests/Lib.A.Tests -&gt; Lib.A.
/// </summary>
public class ProjectRetireTests
{
    const string _guideUrl = "https://github.com/Some-Org/Some-Repo/blob/stable/New.Lib/README.md";

    /// <summary>
    /// A leaf package is retired with a reason: its code is deleted, its project becomes the tombstone with its
    /// MSBuild ".targets" and its documentation, and this lands on the "dev/" branch, uncommitted.
    /// </summary>
    [Test]
    public async Task retire_a_package_with_a_reason_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Use Lib.A directly." )).ShouldBeTrue();

        var folder = repo.WorkingFolderPath.AppendPart( "Lib.B" );
        File.Exists( folder.AppendPart( "Code.cs" ) ).ShouldBeFalse( "The code is deleted." );
        var csproj = File.ReadAllText( folder.AppendPart( "Lib.B.csproj" ) );
        csproj.ShouldContain( "<TargetFramework>net10.0</TargetFramework>" );
        csproj.ShouldContain( "<IncludeBuildOutput>false</IncludeBuildOutput>" );
        csproj.ShouldContain( "<Description>Deprecated: Use Lib.A directly.</Description>" );
        csproj.ShouldContain( @"<PackagePath>buildTransitive\Lib.B.targets</PackagePath>" );
        csproj.ShouldNotContain( "ProjectReference", customMessage: "A tombstone has no dependencies." );
        var targets = File.ReadAllText( folder.Combine( "MSBuild/Lib.B.targets" ) );
        targets.ShouldContain( """<Target Name="Lib_B_IsDeprecated" BeforeTargets="ResolveAssemblyReferences">""" );
        targets.ShouldContain( """Text="Package 'Lib.B' is deprecated and has no replacement: Use Lib.A directly." """ );
        // A new file has the newline of the platform.
        var readme = File.ReadAllText( folder.AppendPart( "README.md" ) );
        readme.ShouldStartWith( $"# Lib.B{Environment.NewLine}{Environment.NewLine}**Deprecated: no replacement.**" );
        (readme == readme.ReplaceLineEndings()).ShouldBeTrue( "README.md uses the newline of the platform." );
        (targets == targets.ReplaceLineEndings()).ShouldBeTrue( "The .targets file uses the newline of the platform." );
        File.ReadAllText( folder.Combine( "docs/Package.md" ) ).ShouldContain( "Use Lib.A directly." );
        // Lands on the "dev/" branch, nothing committed.
        using var e = repo.CreateEditor();
        e.GitRepository.CurrentBranchName.ShouldBe( "dev/stable" );
        // A tombstone breaks its consumers: the repository starts a new Major.
        e.GitRepository.Repository.Tags.Select( t => t.FriendlyName ).ShouldContain( "v2.0.0+fake" );
        e.GitRepository.GetSimpleStatusInfo().IsDirty.ShouldBeTrue();
    }

    /// <summary>
    /// A package that the World doesn't produce is given by the URL of its README: the package is named after its folder.
    /// </summary>
    [Test]
    public async Task retire_a_package_replaced_by_an_external_one_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--replacement", _guideUrl )).ShouldBeTrue();

        var folder = repo.WorkingFolderPath.AppendPart( "Lib.B" );
        File.ReadAllText( folder.Combine( "MSBuild/Lib.B.targets" ) )
            .ShouldContain( $"""Text="Package 'Lib.B' is deprecated and must be replaced by 'New.Lib': see {_guideUrl}." """ );
        File.ReadAllText( folder.AppendPart( "Lib.B.csproj" ) ).ShouldContain( "<Description>Deprecated: replaced by New.Lib.</Description>" );
        File.ReadAllText( folder.Combine( "docs/Package.md" ) )
            .ShouldStartWith( $"**Deprecated: replaced by `New.Lib`** ([documentation]({_guideUrl}))." );
    }

    /// <summary>
    /// A package still used in the World can't be retired: the consumers are listed (a test project included, with
    /// the "--with-tests" hint) and nothing changes.
    /// </summary>
    [Test]
    public async Task a_used_package_cannot_be_retired_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.A", "--reason", "Obsolete." )).ShouldBeFalse();
            var error = logs.ShouldContain( t => t.StartsWith( "The retired packages must not be used any more in the World:" ) );
            logs.ShouldContain( t => t.Contains( "'X-Libs/Lib.B/Lib.B.csproj' references the project 'Lib.A'." )
                                     && t.Contains( "'X-Libs/Tests/Lib.A.Tests/Lib.A.Tests.csproj' references the project 'Lib.A'." )
                                     && t.Contains( "--with-tests" ) );
        }
        using var e = repo.CreateEditor();
        e.GitRepository.GetSimpleStatusInfo().IsDirty.ShouldBeFalse();
    }

    /// <summary>
    /// Once its consumer Lib.B is a tombstone (that has no dependencies), Lib.A can be retired: "--with-tests" deletes
    /// its test project and removes it from the solution.
    /// </summary>
    [Test]
    public async Task with_tests_deletes_the_test_projects_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is retired." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.A", "--replacement", _guideUrl, "--with-tests" )).ShouldBeTrue();

        var root = repo.WorkingFolderPath;
        File.Exists( root.Combine( "Lib.A/MSBuild/Lib.A.targets" ) ).ShouldBeTrue();
        Directory.Exists( root.Combine( "Tests" ) ).ShouldBeFalse();
        File.ReadAllText( root.AppendPart( repo.SolutionFileName ) ).ShouldNotContain( "Lib.A.Tests" );
        // The pending "v2.0.0+fake" of the first retirement is already a new Major: no other one.
        using( var e = repo.CreateEditor() )
        {
            var tags = e.GitRepository.Repository.Tags.Select( t => t.FriendlyName ).ToList();
            tags.ShouldContain( "v2.0.0+fake" );
            tags.ShouldNotContain( "v3.0.0+fake" );
        }
        // Retired again: it is already a tombstone.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.A is retired." )).ShouldBeTrue();
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.A", "--reason", "Obsolete." )).ShouldBeFalse();
            logs.ShouldContain( "Project 'X-Libs/Lib.A/Lib.A.csproj' is already a tombstone." );
        }
    }

    /// <summary>
    /// The replacement produced by the World gives its documentation URL from its repository: an origin that is not
    /// an http(s) one (the file system remotes of the tests) can't, and a dry run changes nothing.
    /// </summary>
    [Test]
    public async Task checks_and_dry_run_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B" )).ShouldBeFalse();
            logs.ShouldContain( "A tombstone says what to do: --replacement or --reason (or both) must be specified." );
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--replacement", "Lib.C" )).ShouldBeFalse();
            logs.ShouldContain( t => t.StartsWith( "The documentation of the replacement can't be derived from the origin 'file://" ) );
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--replacement", "Unknown.Lib" )).ShouldBeFalse();
            logs.ShouldContain( "No project of the World produces 'Unknown.Lib': --replacement must be the URL of its README ('.../Unknown.Lib/README.md')." );
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--replacement", "https://example.com/doc.html" )).ShouldBeFalse();
            logs.ShouldContain( "The --replacement URL 'https://example.com/doc.html' must be the README of the replacement: '.../<PackageId>/README.md'." );
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.A.Tests", "--reason", "Obsolete." )).ShouldBeFalse();
            logs.ShouldContain( "Project 'X-Libs/Tests/Lib.A.Tests/Lib.A.Tests.csproj' produces no package: there is nothing to retire, delete it." );
        }
        stack.Screen.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete.", "--dry-run" )).ShouldBeTrue();
        var screen = stack.Screen.ToString();
        screen.ShouldContain( "Dry run: nothing is changed." );
        screen.ShouldContain( "Package 'Lib.B' is deprecated and has no replacement: Obsolete." );
        screen.ShouldContain( "Starting version of 'X-Libs': 'v2.0.0+fake' (a tombstone breaks its consumers: a new Major)." );
        using var e = repo.CreateEditor();
        e.GitRepository.GetSimpleStatusInfo().IsDirty.ShouldBeFalse();
    }

    /// <summary>
    /// A tombstone is published once: once its stable version is published, a build of the root branch is blocked
    /// until "ckli issue --fix" removes the project (its folder and its solution entry, committed on "dev/stable").
    /// </summary>
    [Test]
    public async Task a_published_tombstone_must_be_removed_from_the_root_branch_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeTrue();
        // The solution uses LF: the fix that removes the tombstone project must keep it.
        var slnx = repo.WorkingFolderPath.AppendPart( repo.SolutionFileName );
        File.WriteAllText( slnx, File.ReadAllText( slnx ).ReplaceLineEndings( "\n" ) );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is retired." )).ShouldBeTrue();
        // Not published yet: nothing blocks.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();

        // The tombstone v2.0.0 is published: the next build of the root branch is blocked.
        TestHelper.TouchAndCommit( repo.WorkingFolderPath, branchName: null );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeFalse();
            logs.ShouldContain( "Tombstone 'Lib.B' of 'X-Libs' is published (v2.0.0): it must be removed from 'stable' before building it. Run 'ckli issue --fix'." );
        }
        stack.Screen.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue" )).ShouldBeTrue();
        stack.Screen.ToString().ShouldContain( "Folder 'Lib.B' must be deleted." );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue", "--fix" )).ShouldBeTrue();

        // The fix is committed on "dev/stable" (the checked out branch is restored).
        using( var e = repo.CreateEditor() )
        {
            e.GitRepository.GetSimpleStatusInfo().IsDirty.ShouldBeFalse();
            var tip = e.GitRepository.Repository.Branches["dev/stable"].ShouldNotBeNull().Tip;
            tip.Tree["Lib.B"].ShouldBeNull();
            var solution = ((LibGit2Sharp.Blob)tip.Tree[repo.SolutionFileName].Target).GetContentText();
            solution.ShouldNotContain( "Lib.B" );
            solution.Contains( '\r' ).ShouldBeFalse( "The rewritten solution keeps its LF newline." );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeTrue();
    }

    /// <summary>
    /// The published profile says which of its packages are tombstones, and every later profile keeps the retired
    /// package with its tombstone version, until the package is produced again.
    /// </summary>
    [Test]
    public async Task the_published_profiles_know_the_tombstones_and_the_retired_packages_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is retired." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();

        var folder = new CKli.Publish.Plugin.PublishedFolder( stack.StackRoot.AppendPart( CKli.Core.StackRepository.PublicStackName )
                                                                             .AppendPart( "Published" ) );
        var withTombstone = folder.Profiles.First();
        withTombstone.ProducedPackages["Lib.B"].Version.ToString().ShouldBe( "2.0.0" );
        withTombstone.Tombstones.ShouldBe( ["Lib.B"] );
        withTombstone.IsTombstone( "Lib.A" ).ShouldBeFalse();
        withTombstone.Retired.Select( r => r.ToString() ).ShouldBe( ["Lib.B@2.0.0"] );
        // The local profile, written by the build of the publication, knows them as the publication does.
        var localPath = stack.StackRoot.AppendPart( CKli.Core.StackRepository.PublicStackName ).Combine( "$Local/LocalProfile.json" );
        var local = CK.Packaging.Abstractions.PublishedProfile.Parse( File.ReadAllBytes( localPath ) );
        local.ProducedPackages.Values.Select( p => p.ToString() ).Order().ShouldBe( withTombstone.ProducedPackages.Values.Select( p => p.ToString() ).Order() );
        local.Tombstones.ShouldBe( ["Lib.B"] );
        local.Retired.Select( r => r.ToString() ).ShouldBe( ["Lib.B@2.0.0"] );

        // The tombstone project is removed: the next profile doesn't produce it but still knows it is retired.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue", "--fix" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();
        folder.Reload();
        var after = folder.Profiles.First();
        after.Version.ShouldBeGreaterThan( withTombstone.Version );
        after.ProducedPackages.ContainsKey( "Lib.B" ).ShouldBeFalse();
        after.Tombstones.ShouldBeEmpty();
        after.Retired.Select( r => r.ToString() ).ShouldBe( ["Lib.B@2.0.0"] );
        local = CK.Packaging.Abstractions.PublishedProfile.Parse( File.ReadAllBytes( localPath ) );
        local.Tombstones.ShouldBeEmpty();
        local.Retired.Select( r => r.ToString() ).ShouldBe( ["Lib.B@2.0.0"], "The retired packages of the previous publications." );

        // Lib.B is reborn: it leaves the retired packages.
        var root = repo.WorkingFolderPath;
        Directory.CreateDirectory( root.AppendPart( "Lib.B" ) );
        File.WriteAllText( root.Combine( "Lib.B/Lib.B.csproj" ), """
            <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """ );
        var slnx = root.AppendPart( repo.SolutionFileName );
        File.WriteAllText( slnx, File.ReadAllText( slnx ).Replace( "</Solution>", """
                <Project Path="Lib.B/Lib.B.csproj" />
            </Solution>
            """ ) );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is back." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();
        folder.Reload();
        var reborn = folder.Profiles.First();
        reborn.ProducedPackages.ContainsKey( "Lib.B" ).ShouldBeTrue();
        reborn.Tombstones.ShouldBeEmpty();
        reborn.Retired.ShouldBeEmpty();
    }

    /// <summary>
    /// The stable versions of a package published before its retirement are not its tombstone: the tombstone is
    /// published only by a stable version built from it. Until then, the root branch keeps it and builds it.
    /// </summary>
    [Test]
    public async Task a_live_stable_version_is_not_the_published_tombstone_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );
        // Lib.B is published alive (v1.0.1).
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is retired." )).ShouldBeTrue();

        // v1.0.1 is not the tombstone: nothing must be removed, the build is not blocked.
        stack.Screen.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue" )).ShouldBeTrue();
        stack.Screen.ToString().ShouldNotContain( "Lib.B" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "build" )).ShouldBeTrue();

        // The tombstone v2.0.0 is published: now it must be removed.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();
        stack.Screen.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue" )).ShouldBeTrue();
        stack.Screen.ToString().ShouldContain( "Folder 'Lib.B' must be deleted." );
    }

    /// <summary>
    /// A package without assembly is not a tombstone: a "dotnet new" template package doesn't include its build output
    /// either. A tombstone packs a "buildTransitive/&lt;PackageId&gt;.targets": a former manual one, whose package path
    /// is a folder (the file name comes from the Include), is still one.
    /// </summary>
    [Test]
    public async Task a_package_without_assembly_is_not_always_a_tombstone_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var repo = await stack.DefaultWorld.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );
        var root = repo.WorkingFolderPath;
        // Lib.T is a template package.
        Directory.CreateDirectory( root.AppendPart( "Lib.T" ) );
        File.WriteAllText( root.Combine( "Lib.T/Lib.T.csproj" ), """
            <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <PackageType>Template</PackageType>
                    <IncludeBuildOutput>false</IncludeBuildOutput>
                </PropertyGroup>
                <ItemGroup>
                    <Content Include="templates/**/*" Exclude="templates/**/bin/**;templates/**/obj/**" />
                </ItemGroup>
            </Project>
            """ );
        var slnx = root.AppendPart( repo.SolutionFileName );
        File.WriteAllText( slnx, File.ReadAllText( slnx ).Replace( "</Solution>", """
                <Project Path="Lib.T/Lib.T.csproj" />
            </Solution>
            """ ) );
        // Lib.B is a former manual tombstone.
        File.Delete( root.Combine( "Lib.B/Code.cs" ) );
        File.WriteAllText( root.Combine( "Lib.B/Lib.B.csproj" ), """
            <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IncludeBuildOutput>false</IncludeBuildOutput>
                </PropertyGroup>
                <ItemGroup>
                    <None Include="buildTransitive/Lib.B.targets" Pack="true" PackagePath="buildTransitive/" />
                </ItemGroup>
            </Project>
            """ );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "A template package and a manual tombstone." )).ShouldBeTrue();

        // "project retire" takes the manual tombstone for one, not the template package.
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeFalse();
            logs.ShouldContain( "Project 'X-Libs/Lib.B/Lib.B.csproj' is already a tombstone." );
        }
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.T", "--reason", "Obsolete.", "--dry-run" )).ShouldBeTrue();

        // Both are published: only the tombstone must be removed from the root branch.
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "publish", "--regular" )).ShouldBeTrue();
        stack.Screen.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "issue" )).ShouldBeTrue();
        var screen = stack.Screen.ToString();
        screen.ShouldContain( "Folder 'Lib.B' must be deleted." );
        screen.ShouldNotContain( "Lib.T" );
    }

    /// <summary>
    /// Out of the root branch, the tombstone's new Major is a branch fake: it is on "dev/sierra", the root branch
    /// doesn't contain it, and the root's next version is unchanged. A pending branch fake of the branch is reused
    /// by a second retirement on the same branch.
    /// </summary>
    [Test]
    public async Task a_retirement_on_a_branch_sets_a_branch_fake_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync().ConfigureAwait( false );
        var world = stack.DefaultWorld;
        var repo = await world.CreateRepoAsync( "X-Libs", "v1.0.0" ).ConfigureAwait( false );
        await AddLibrariesAsync( repo ).ConfigureAwait( false );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "open", "sierra", "--link", "Full" )).ShouldBeTrue();

        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.B", "--reason", "Obsolete." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.B is retired." )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "project", "retire", "Lib.A", "--reason", "Obsolete.", "--with-tests" )).ShouldBeTrue();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Lib.A is retired." )).ShouldBeTrue();

        using( var e = repo.CreateEditor() )
        {
            var git = e.GitRepository.Repository;
            git.Tags.Select( t => t.FriendlyName ).Where( n => n.EndsWith( "+fake" ) ).ShouldBe( ["v2.0.0+fake"] );
            var fakeCommit = (LibGit2Sharp.Commit)git.Tags["v2.0.0+fake"].PeeledTarget;
            git.ObjectDatabase.FindMergeBase( fakeCommit, git.Branches["dev/sierra"].Tip ).ShouldNotBeNull().Sha.ShouldBe( fakeCommit.Sha );
            git.ObjectDatabase.FindMergeBase( fakeCommit, git.Branches["dev/stable"].Tip )?.Sha.ShouldNotBe( fakeCommit.Sha );
            e.GitRepository.PersistentDeferredPushRefSpecs.ShouldBe( ["+refs/tags/v2.0.0+fake"] );
        }

        // On "sierra", the tombstones build the new Major. On "stable", the next version is a patch.
        var display = stack.Screen;
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--dry-run" )).ShouldBeTrue();
        display.ToString().ShouldContain( "→ ⏚/v2.0.0-sierra.0.ci.2 (FakeVersion, CodeChange)" );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "branch", "switch", "stable" )).ShouldBeTrue();
        display.Clear();
        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--dry-run" )).ShouldBeTrue();
        display.ToString().ShouldContain( "X-Libs v1.0.0 → ⏚/v1.0.1--ci.1 (CodeChange)" );
    }

    internal static async Task AddLibrariesAsync( FakeBuildRepo repo )
    {
        var root = repo.WorkingFolderPath;
        WriteProject( root, "Lib.C", null );
        WriteProject( root, "Lib.A", @"..\Lib.C\Lib.C.csproj" );
        WriteProject( root, "Lib.B", @"..\Lib.A\Lib.A.csproj" );
        WriteProject( root, "Tests/Lib.A.Tests", @"..\..\Lib.A\Lib.A.csproj" );
        File.WriteAllText( root.Combine( "Lib.B/Code.cs" ), "namespace Lib.B; public class C {}" );
        var slnx = root.AppendPart( repo.SolutionFileName );
        File.WriteAllText( slnx, File.ReadAllText( slnx ).Replace( "</Solution>", """
                <Folder Name="/Tests/">
                    <Project Path="Tests/Lib.A.Tests/Lib.A.Tests.csproj" />
                </Folder>
                <Project Path="Lib.A/Lib.A.csproj" />
                <Project Path="Lib.B/Lib.B.csproj" />
                <Project Path="Lib.C/Lib.C.csproj" />
            </Solution>
            """ ) );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, repo.Root, "commit", "Added libraries." )).ShouldBeTrue();

        static void WriteProject( NormalizedPath root, NormalizedPath folder, string? projectReference )
        {
            var name = folder.LastPart;
            Directory.CreateDirectory( root.Combine( folder ) );
            var reference = projectReference == null ? "" : $"""<ProjectReference Include="{projectReference}" />""";
            File.WriteAllText( root.Combine( folder ).AppendPart( name + ".csproj" ), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                    <ItemGroup>
                        {reference}
                    </ItemGroup>
                </Project>
                """ );
        }
    }
}
