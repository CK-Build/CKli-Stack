using CK.Core;
using CKli;
using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace Plugins.Tests;

/// <summary>
/// The "--json" flag: the commands that support it set the "data" of the <see cref="JsonScreen"/> instead of
/// displaying. The CLI selects the JsonScreen when the command line contains "--json", a test sets it with
/// <see cref="CKliEnv.SetScreen(IScreen)"/>.
/// </summary>
public class JsonOutputTests
{
    [Test]
    public async Task status_json_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        await world.CreateRepoAsync( "X-Consumer", "v0.1.1", references: [rCore] ).ConfigureAwait( false );

        var context = world.WorldRoot.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "status", "--json" )).ShouldBeTrue();
        ToPortableString( context ).ShouldBe( """
            {
              "command": "status",
              "success": true,
              "data": {
                "stack": {
                  "name": "Test",
                  "isPublic": true,
                  "workingFolder": "<Cloned>/status_json_Async/Test/.PublicStack",
                  "originUrl": "file:///<Cloned>/status_json_Async/bare/Test-Stack"
                },
                "world": "Test",
                "worldRepoCount": 2,
                "repos": [
                  {
                    "name": "X-Core",
                    "path": "<Cloned>/status_json_Async/Test/X-Core",
                    "index": 0,
                    "branch": "dev/stable",
                    "dirty": false,
                    "operation": null,
                    "conflicts": 0,
                    "ahead": null,
                    "behind": null,
                    "originUrl": "file:///<Cloned>/status_json_Async/bare/X-Core",
                    "statusError": null
                  },
                  {
                    "name": "X-Consumer",
                    "path": "<Cloned>/status_json_Async/Test/X-Consumer",
                    "index": 1,
                    "branch": "dev/stable",
                    "dirty": false,
                    "operation": null,
                    "conflicts": 0,
                    "ahead": null,
                    "behind": null,
                    "originUrl": "file:///<Cloned>/status_json_Async/bare/X-Consumer",
                    "statusError": null
                  }
                ]
              },
              "messages": []
            }
            """ );
    }

    [Test]
    public async Task build_and_publish_json_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var rCore = await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );
        await world.CreateRepoAsync( "X-Consumer", "v0.1.1", references: [rCore] ).ConfigureAwait( false );
        TestHelper.TouchAndCommit( rCore.WorkingFolderPath, branchName: "dev/stable" );

        // The roadmap and the outcome of each build.
        var context = world.WorldRoot.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "build", "--json" )).ShouldBeTrue();
        ToPortableString( context ).ShouldBe( """
            {
              "command": "build",
              "success": true,
              "data": {
                "roadmap": {
                  "branch": "stable",
                  "ciBuildMode": "CI",
                  "isPullBuild": false,
                  "mustPublish": false,
                  "dryRun": false,
                  "focus": false,
                  "publishableStatus": "Build",
                  "buildCount": 2,
                  "solutions": [
                    {
                      "repo": "X-Core",
                      "rank": 0,
                      "isPivot": false,
                      "isPivotUpstream": false,
                      "currentVersion": "1.0.1",
                      "mustBuild": true,
                      "buildNumber": 1,
                      "targetVersion": "1.0.2--ci.1",
                      "buildReasons": [
                        "CodeChange"
                      ],
                      "updates": {
                        "upstreams": 0,
                        "configuration": 0,
                        "discrepancies": 0
                      },
                      "hasPendingUpdates": false,
                      "isOutOfFocus": false,
                      "testStatus": "WillTest",
                      "publishableStatus": "Build"
                    },
                    {
                      "repo": "X-Consumer",
                      "rank": 1,
                      "isPivot": false,
                      "isPivotUpstream": false,
                      "currentVersion": "0.1.1",
                      "mustBuild": true,
                      "buildNumber": 2,
                      "targetVersion": "0.1.2--ci.1",
                      "buildReasons": [
                        "UpstreamBuild"
                      ],
                      "updates": {
                        "upstreams": 0,
                        "configuration": 0,
                        "discrepancies": 0
                      },
                      "hasPendingUpdates": false,
                      "isOutOfFocus": false,
                      "testStatus": "WillTest",
                      "publishableStatus": "Build"
                    }
                  ]
                },
                "builds": [
                  {
                    "repo": "X-Core",
                    "buildNumber": 1,
                    "targetVersion": "1.0.2--ci.1",
                    "success": true,
                    "alreadyBuilt": false,
                    "produced": [
                      "X.Core@1.0.2--ci.1"
                    ],
                    "failedStep": null,
                    "logFile": null,
                    "messages": []
                  },
                  {
                    "repo": "X-Consumer",
                    "buildNumber": 2,
                    "targetVersion": "0.1.2--ci.1",
                    "success": true,
                    "alreadyBuilt": false,
                    "produced": [
                      "X.Consumer@0.1.2--ci.1"
                    ],
                    "failedStep": null,
                    "logFile": null,
                    "messages": []
                  }
                ]
              },
              "messages": []
            }
            """ );

        // The publish verdict of a dry run. The pull that the publication does first (World.PullAsync) is not
        // "ckli pull": it sets no data.
        context = world.WorldRoot.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "publish", "--dry-run", "--json" )).ShouldBeTrue();
        ToPortableString( context ).ShouldBe( """
            {
              "command": "publish",
              "success": true,
              "data": {
                "roadmap": {
                  "branch": "stable",
                  "ciBuildMode": "CI",
                  "isPullBuild": false,
                  "mustPublish": true,
                  "dryRun": true,
                  "focus": false,
                  "publishableStatus": "PublishRequired",
                  "buildCount": 0,
                  "solutions": [
                    {
                      "repo": "X-Core",
                      "rank": 0,
                      "isPivot": false,
                      "isPivotUpstream": false,
                      "currentVersion": "1.0.2--ci.1",
                      "mustBuild": false,
                      "buildNumber": 0,
                      "targetVersion": null,
                      "buildReasons": [],
                      "updates": {
                        "upstreams": 0,
                        "configuration": 0,
                        "discrepancies": 0
                      },
                      "hasPendingUpdates": false,
                      "isOutOfFocus": false,
                      "testStatus": "Tested",
                      "publishableStatus": "PublishRequired"
                    },
                    {
                      "repo": "X-Consumer",
                      "rank": 1,
                      "isPivot": false,
                      "isPivotUpstream": false,
                      "currentVersion": "0.1.2--ci.1",
                      "mustBuild": false,
                      "buildNumber": 0,
                      "targetVersion": null,
                      "buildReasons": [],
                      "updates": {
                        "upstreams": 0,
                        "configuration": 0,
                        "discrepancies": 0
                      },
                      "hasPendingUpdates": false,
                      "isOutOfFocus": false,
                      "testStatus": "Tested",
                      "publishableStatus": "PublishRequired"
                    }
                  ]
                },
                "publish": {
                  "canPublish": true,
                  "status": "PublishRequired",
                  "gate": {
                    "isValid": true,
                    "requiredPublications": [],
                    "alreadyPublishedAliens": [],
                    "discrepancies": [],
                    "solutionsToBuild": [],
                    "buildingAliens": [],
                    "missingArtifacts": []
                  }
                }
              },
              "messages": []
            }
            """ );
    }

    /// <summary>
    /// The other commands that support the flag: their documents are only checked on their key values.
    /// </summary>
    [Test]
    public async Task issue_branch_list_fix_info_and_tag_list_json_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;
        await world.CreateRepoAsync( "X-Core", "v1.0.1" ).ConfigureAwait( false );

        var data = await ExecJsonAsync( world.WorldRoot, "issue", "--all" ).ConfigureAwait( false );
        data["issues"].ShouldBeOfType<JsonArray>().Count.ShouldBe( 0 );

        data = await ExecJsonAsync( world.WorldRoot, "branch", "list" ).ConfigureAwait( false );
        var branches = data["branches"].ShouldBeOfType<JsonArray>();
        branches.Count.ShouldBeGreaterThan( 0 );
        branches[0]!["name"]!.GetValue<string>().ShouldBe( "stable" );
        branches[0]!["repoCount"]!.GetValue<int>().ShouldBe( 1 );

        data = await ExecJsonAsync( world.WorldRoot, "fix", "info" ).ConfigureAwait( false );
        data.ContainsKey( "workflow" ).ShouldBeTrue();
        data["workflow"].ShouldBeNull();

        data = await ExecJsonAsync( world.WorldRoot, "tag", "list", "--local", "--all" ).ConfigureAwait( false );
        var repo = data["repos"].ShouldBeOfType<JsonArray>().Single()!;
        repo["repo"]!.GetValue<string>().ShouldBe( "X-Core" );
        repo["local"]!["tags"]!.AsArray().Select( t => t!["name"]!.GetValue<string>() ).ShouldContain( "v1.0.1" );
    }

    /// <summary>
    /// A command that doesn't support the flag leaves it in its command line: it is an unexpected argument. The
    /// help that the generic code displays is in the "display" of the document.
    /// </summary>
    [Test]
    public async Task unsupported_command_reports_the_unexpected_json_argument_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        var context = world.WorldRoot.SetScreen( new JsonScreen() );
        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, context, "world", "reference", "list", "--json" )).ShouldBeFalse();
            logs.ShouldContain( "Unexpected arguments: '--json'." );
        }
        var doc = JsonNode.Parse( context.Screen.ToString() )!;
        doc["command"]!.GetValue<string>().ShouldBe( "world reference list" );
        doc["success"]!.GetValue<bool>().ShouldBeFalse();
        doc["display"].ShouldBeOfType<JsonArray>().Count.ShouldBeGreaterThan( 0 );
    }

    [Test]
    public async Task json_flag_requires_the_JsonScreen_Async()
    {
        using var testEnv = await TestHelper.CKliCreateFakeBuildTestEnvAsync().ConfigureAwait( false );
        var stack = await testEnv.CreateStackAsync( pluginConfigurationEditor: Helper.ConfigureFakeFeeds ).ConfigureAwait( false );
        var world = stack.DefaultWorld;

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            (await CKliCommands.ExecAsync( TestHelper.Monitor, world.WorldRoot, "status", "--json" )).ShouldBeFalse();
            logs.ShouldContain( "The '--json' flag requires the JSON screen (the current screen is a 'StringScreen')." );
        }
    }

    static async Task<JsonObject> ExecJsonAsync( CKliEnv context, params string[] command )
    {
        context = context.SetScreen( new JsonScreen() );
        (await CKliCommands.ExecAsync( TestHelper.Monitor, context, [.. command, "--json"] )).ShouldBeTrue();
        var doc = JsonNode.Parse( context.Screen.ToString() )!;
        doc["success"]!.GetValue<bool>().ShouldBeTrue();
        return doc["data"].ShouldBeOfType<JsonObject>();
    }

    // The JSON paths are NormalizedPath ('/' separators) and the origin urls are "file:///" ones.
    static string ToPortableString( CKliEnv context )
    {
        var s = context.Screen.ToString()
                       .Replace( TestHelper.CKliClonedPath.Path, "<Cloned>" )
                       .Replace( TestHelper.CKliRemotesPath.Path, "<Remotes>" );
        return Regex.Replace( s, " +(?=\r?\n|$)", "" );
    }
}
