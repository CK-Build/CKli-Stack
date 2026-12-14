using CK.Core;
using CK.Monitoring;
using CKli;
using CKli.Core;
using CKli.Publish.Plugin;
using LibGit2Sharp;
using NUnit.Framework;
using Shouldly;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// How the shallow read of a solution sees the &lt;PackageReference&gt; of a project: a Roslyn component
/// (&lt;IsRoslynComponent&gt;true&lt;/IsRoslynComponent&gt;) has no dependency at all, and a
/// &lt;PackageReference Remove="..." /&gt; removes a package from what a project inherits. A
/// &lt;PackageReference Update="..." /&gt; can only change metadata, not the version.
/// These tests use the fake build harness only.
/// </summary>
public class PackageReferenceReadingTests
{
    /// <summary>
    /// The "Directory.Build.props" and "Directory.Packages.props" of the repository root are read like the ones of any
    /// other folder: a project inherits them. They used to be skipped (the walk stopped on the root's empty path before
    /// loading its files), so their references were neither consumed nor updated, and Central Package Management (whose
    /// "Directory.Packages.props" is at the root) was invisible.
    /// </summary>
    [Test]
    public async Task the_root_props_files_are_read_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: BoundsConfiguration( "Ext.Bounded", "2.0.0[LockMajor]" ) )
                                 .ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        using( var e = rCore.CreateEditor() )
        {
            // Out of its bound: the build brings it back to the bound's base version.
            AddFile( e, "Directory.Build.props", """
                <Project>
                    <ItemGroup>
                        <PackageReference Include="Ext.Bounded" Version="1.0.0" />
                    </ItemGroup>
                </Project>
                """ );
            AddFile( e, "Directory.Packages.props", """
                <Project>
                    <ItemGroup>
                        <PackageVersion Include="Ext.Central" Version="1.0.0" />
                    </ItemGroup>
                </Project>
                """ );
            TestHelper.TouchAndCommit( e.GitRepository.Repository, "X.Core/X.Core.csproj", "dev/stable", "Referencing 'Ext.Central'.", content =>
            {
                content.ShouldNotBeNull();
                return content.Replace( "</ItemGroup>", """
                        <PackageReference Include="Ext.Central" />
                    </ItemGroup>
                    """ );
            } );
        }

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();

        PublishedDependencies( stack ).ShouldBe( ["Ext.Bounded@2.0.0", "Ext.Central@1.0.0"], ignoreOrder: true );
        // A non CI build integrates "dev/stable" and commits its "Updated dependencies." on "stable".
        ReadFile( rCore, "stable", "Directory.Build.props" )
            .ShouldContain( """<PackageReference Include="Ext.Bounded" Version="2.0.0" />""" );
    }

    /// <summary>
    /// An analyzer pins the version of the compiler packages it is built against: its references (and the ones it
    /// inherits from a "Directory.Build.props") are neither consumed, nor checked by the one version per package rule,
    /// nor updated by the build.
    /// </summary>
    [Test]
    public async Task a_Roslyn_component_has_no_dependency_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: BoundsConfiguration( "Ext.Bounded", "2.0.0[LockMajor]" ) )
                                 .ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        using( var e = rCore.CreateEditor() )
        {
            // Out of its bound: the build brings it back to the bound's base version.
            e.AddOrUpdateReference( rCore.DefaultProjectName, "Ext.Bounded", SVersion.Parse( "1.0.0" ), "dev/stable" );
            AddFile( e, "Analyzers/Directory.Build.props", """
                <Project>
                    <ItemGroup>
                        <PackageReference Include="Ext.Inherited" Version="1.0.0" />
                    </ItemGroup>
                </Project>
                """ );
            // "True": the property value is case insensitive, like in MSBuild.
            // Read, Ext.Bounded 1.5.0 would be a second version of Ext.Bounded in this repository: an error.
            AddProject( e, rCore, "Analyzers/X.Analyzer/X.Analyzer.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup>
                        <TargetFramework>netstandard2.0</TargetFramework>
                        <IsRoslynComponent>True</IsRoslynComponent>
                    </PropertyGroup>
                    <ItemGroup>
                        <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" />
                        <PackageReference Include="Ext.Bounded" Version="1.5.0" />
                    </ItemGroup>
                </Project>
                """ );
        }

        (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();

        // The inherited Ext.Inherited is only inherited by the Roslyn component: it is not consumed either.
        PublishedDependencies( stack ).ShouldBe( ["Ext.Bounded@2.0.0"] );

        // A non CI build integrates "dev/stable" and commits its "Updated dependencies." on "stable".
        var analyzer = ReadFile( rCore, "stable", "Analyzers/X.Analyzer/X.Analyzer.csproj" );
        analyzer.ShouldContain( """<PackageReference Include="Ext.Bounded" Version="1.5.0" />""", customMessage: "Never updated." );
        ReadFile( rCore, "stable", "X.Core/X.Core.csproj" )
            .ShouldContain( """<PackageReference Include="Ext.Bounded" Version="2.0.0" />""" );
    }

    /// <summary>
    /// A &lt;PackageReference Remove="..." /&gt; is no more an error: it removes the package from what the project
    /// inherits (and from its own previous references). A "Directory.Build.props" reference is consumed if at least
    /// one project inherits it and doesn't remove it. A Remove that removes nothing is only a warning.
    /// </summary>
    [Test]
    public async Task PackageReference_Remove_is_honored_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        using( var e = rCore.CreateEditor() )
        {
            AddFile( e, "src/Directory.Build.props", """
                <Project>
                    <ItemGroup>
                        <PackageReference Include="Ext.Common" Version="1.0.0" />
                        <PackageReference Include="Ext.Gone" Version="1.0.0" />
                        <PackageReference Include="Ext.Kept" Version="1.0.0" />
                    </ItemGroup>
                </Project>
                """ );
            AddProject( e, rCore, "src/X.A/X.A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                    <ItemGroup>
                        <PackageReference Remove="Ext.Gone; Ext.Kept" />
                        <PackageReference Include="Ext.Own" Version="1.0.0" />
                        <PackageReference Update="Ext.Common" PrivateAssets="all" />
                    </ItemGroup>
                </Project>
                """ );
            // Ext.Kept is not removed by X.B: it is consumed. Its own Ext.Dropped is removed after it.
            // The Update of X.A only changes metadata: it is skipped.
            AddProject( e, rCore, "src/X.B/X.B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                    <ItemGroup>
                        <PackageReference Include="Ext.Dropped" Version="1.0.0" />
                        <PackageReference Remove="Ext.Gone" />
                        <PackageReference Remove="Ext.Dropped" />
                        <PackageReference Remove="Ext.Missing" />
                    </ItemGroup>
                </Project>
                """ );
        }

        // A GrandOutput memory collector, not TestHelper.Monitor.CollectTexts: the solutions are also read on the
        // per solution monitors of the roadmap. ExtractCurrentTexts() waits for the dispatcher before returning.
        using( var logs = GrandOutput.Default!.CreateMemoryCollector( 1000 ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "publish", "--regular" )).ShouldBeTrue();
            var texts = logs.ExtractCurrentTexts();
            texts.ShouldContain( t => t.Contains( """'<PackageReference Remove="Ext.Missing" />' in 'src/X.B/X.B.csproj' removes nothing""" ),
                                 customMessage: texts.Concatenate( Environment.NewLine ) );
            texts.ShouldNotContain( t => t.Contains( "removes nothing" ) && !t.Contains( "Ext.Missing" ),
                                    customMessage: texts.Concatenate( Environment.NewLine ) );
        }
        PublishedDependencies( stack ).ShouldBe( ["Ext.Common@1.0.0", "Ext.Kept@1.0.0", "Ext.Own@1.0.0"], ignoreOrder: true );
    }

    /// <summary>
    /// A &lt;PackageReference Update="..." /&gt; that changes the version of an inherited reference would give the
    /// package another version in one project only: the solution cannot be read.
    /// </summary>
    [Test]
    public async Task PackageReference_Update_with_a_version_is_an_error_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        using( var e = rCore.CreateEditor() )
        {
            AddFile( e, "src/Directory.Build.props", """
                <Project>
                    <ItemGroup>
                        <PackageReference Include="Ext.Common" Version="1.0.0" />
                    </ItemGroup>
                </Project>
                """ );
            AddProject( e, rCore, "src/X.A/X.A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                    <ItemGroup>
                        <PackageReference Update="Ext.Common" Version="2.0.0" />
                    </ItemGroup>
                </Project>
                """ );
        }

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "build", "--regular", "--dry-run" )).ShouldBeFalse();
            logs.ShouldContain( l => l.Contains( "Unsupported version in:" )
                                     && l.Contains( "In file 'src/X.A/X.A.csproj'." )
                                     && l.Contains( """A <PackageReference Update="..." /> can only change metadata""" ),
                                customMessage: logs.Concatenate( Environment.NewLine ) );
        }
    }

    static void AddFile( FakeBuildRepo.Editor e, string path, string content )
    {
        TestHelper.TouchAndCommit( e.GitRepository.Repository, path, "dev/stable", $"Adding '{path}'.", _ => content );
    }

    static void AddProject( FakeBuildRepo.Editor e, FakeBuildRepo repo, string path, string content )
    {
        AddFile( e, path, content );
        TestHelper.TouchAndCommit( e.GitRepository.Repository, repo.SolutionFileName, "dev/stable", $"Adding '{path}' to the solution.", textSlnx =>
        {
            textSlnx.ShouldNotBeNull();
            return textSlnx.Replace( "</Solution>", $"""
                    <Project Path="{path}"/>
                </Solution>
                """ );
        } );
    }

    static string ReadFile( FakeBuildRepo repo, string branchName, string path )
    {
        using var e = repo.CreateEditor();
        var entry = e.GitRepository.Repository.Branches[branchName].ShouldNotBeNull().Tip[path].ShouldNotBeNull();
        return ((Blob)entry.Target).GetContentText();
    }

    static string[] PublishedDependencies( FakeBuildStack stack )
    {
        var folder = new PublishedFolder( stack.StackRoot.AppendPart( StackRepository.PublicStackName )
                                                         .AppendPart( "Published" ) );
        return folder.Profiles.Single().DirectDependencies.Select( x => x.ToString() ).ToArray();
    }

    // Configures the fake feeds and a <VersionTag><Packages> bound.
    static Action<IActivityMonitor, NormalizedPath, XElement> BoundsConfiguration( string name, string bound )
    {
        return ( monitor, stackPath, plugins ) =>
        {
            Helper.ConfigureFakeFeeds( monitor, stackPath, plugins );
            var versionTag = plugins.Element( "VersionTag" ).ShouldNotBeNull();
            versionTag.Add( new XElement( "Packages",
                                new XElement( "Package",
                                    new XAttribute( "Name", name ),
                                    new XAttribute( "Version", bound ) ) ) );
        };
    }
}
