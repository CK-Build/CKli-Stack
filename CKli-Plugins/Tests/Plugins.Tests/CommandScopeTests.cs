using CKli.Core;
using NUnit.Framework;
using Shouldly;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Plugins.Tests;

/// <summary>
/// The description of every command of the Standard Plugins (and its summary when it has one) starts with its scope:
/// [Repo] (the repository it is run from), [Folders] (the repositories below the current folder, the whole World with
/// --all), [World] (the current folder doesn't matter) or [Anywhere] (no World is needed).
/// The intrinsic commands are checked by CKli.Core.Tests.
/// </summary>
[TestFixture]
public partial class CommandScopeTests
{
    static readonly string[] _standardPlugins =
    [
        "CKli.ArtifactHandler.Plugin", "CKli.BranchModel.Plugin", "CKli.Build.Plugin", "CKli.CommonFiles.Plugin",
        "CKli.HotZone.Plugin", "CKli.Migration.Plugin", "CKli.Publish.Plugin", "CKli.ShallowSolution.Plugin",
        "CKli.VersionTag.Plugin"
    ];

    [Test]
    public void every_command_of_the_Standard_Plugins_starts_its_description_with_its_scope()
    {
        // The DescriptionAttribute keeps nothing: the plugin compiler reads it from the code. Its arguments are read
        // from the metadata.
        var commands = _standardPlugins.Select( Assembly.Load )
                                       .SelectMany( a => a.GetTypes() )
                                       .SelectMany( t => t.GetMethods( BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly ) )
                                       .Select( m => (Method: m, Path: GetCommandPath( m )) )
                                       .Where( c => c.Path != null )
                                       .ToList();
        commands.Count.ShouldBeGreaterThan( 25, "Sanity check: the commands are found." );
        var bad = commands.Where( c => !HasScope( c.Method ) ).Select( c => c.Path ).ToList();
        bad.ShouldBeEmpty();
    }

    static string? GetCommandPath( MethodInfo m )
    {
        var a = m.GetCustomAttributesData().FirstOrDefault( a => a.AttributeType == typeof( CommandPathAttribute ) );
        return (string?)a?.ConstructorArguments[0].Value;
    }

    static bool HasScope( MethodInfo m )
    {
        var a = m.GetCustomAttributesData().FirstOrDefault( a => a.AttributeType == typeof( CKli.Core.DescriptionAttribute ) );
        if( a == null ) return false;
        var summary = a.NamedArguments.Where( n => n.MemberName == nameof( CKli.Core.DescriptionAttribute.Summary ) )
                                      .Select( n => (string?)n.TypedValue.Value )
                                      .FirstOrDefault();
        return ScopeTag().IsMatch( (string)a.ConstructorArguments[0].Value! )
               && (summary == null || ScopeTag().IsMatch( summary ));
    }

    [GeneratedRegex( @"^\[(Repo|Folders|World|Anywhere)\] \S" )]
    private static partial Regex ScopeTag();
}
