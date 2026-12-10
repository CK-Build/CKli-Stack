using CK.Core;
using CKli.ArtifactHandler.Plugin;
using CKli.VersionTag.Plugin;
using NUnit.Framework;
using Shouldly;
using System;

namespace Plugins.Tests;

/// <summary>
/// <see cref="DeprecatedTagInfo"/> is the annotation of every "+deprecated" tag, so its textual form is a stored
/// format. A tag holds one or more entries, each one covering some packages (a "Packages:" line) or the whole
/// release (no "Packages:" line: the original format, that must stay readable).
/// </summary>
public class DeprecatedTagInfoTests
{
    static readonly BuildContentInfo _content = new BuildContentInfo( [new PackageInstance( "Dep", SVersion.Parse( "1.0.0" ) )],
                                                                      produced: ["Lib.A", "Lib.B", "Lib.C"],
                                                                      assetFileNames: [] );

    static readonly DateOnly _past = new DateOnly( 2020, 1, 1 );
    static readonly DateOnly _future = new DateOnly( 2999, 1, 1 );

    [Test]
    public void the_original_format_is_a_whole_release_entry()
    {
        var text = """
            Reason: Security issue.
            Expiration: 2999-01-01 (30 days)

            """.ReplaceLineEndings() + _content.ToString();
        DeprecatedTagInfo.TryParse( text, out var info ).ShouldBeTrue();
        info.Entries.Length.ShouldBe( 1 );
        info.Entries[0].IsWholeRelease.ShouldBeTrue();
        info.Entries[0].Reason.ShouldBe( "Security issue." );
        info.Entries[0].Expiration.ShouldBe( _future );
        info.Entries[0].DaysDelay.ShouldBe( 30 );
        info.IsWholeRelease.ShouldBeTrue();
        info.HasExpired.ShouldBeFalse();
        info.ContentInfo.ShouldBe( _content );
        info.ToString().ShouldBe( text );
    }

    [Test]
    public void entries_with_packages_round_trip()
    {
        var info = new DeprecatedTagInfo( _content, [new DeprecationEntry( _future, 30, "Lib.B is retired.", ["Lib.B"] ),
                                                     new DeprecationEntry( _past, 0, "Security issue.", ["Lib.C", "Lib.A"] )] );
        var text = info.ToString();
        text.ShouldBe( """
            Reason: Lib.B is retired.
            Expiration: 2999-01-01 (30 days)
            Packages: Lib.B
            Reason: Security issue.
            Expiration: 2020-01-01 (0 days)
            Packages: Lib.A, Lib.C

            """.ReplaceLineEndings() + _content.ToString() );
        DeprecatedTagInfo.TryParse( text, out var back ).ShouldBeTrue();
        back.Entries.ShouldBe( info.Entries );
        back.ContentInfo.ShouldBe( _content );
    }

    /// <summary>
    /// A package dies at the earliest expiration of the entries that cover it. The release is deprecated when all its
    /// packages are, and dead when all its packages are dead.
    /// </summary>
    [Test]
    public void package_and_release_states()
    {
        var partial = new DeprecatedTagInfo( _content, [new DeprecationEntry( _past, 0, "Gone.", ["Lib.A"] )] );
        partial.IsDeprecated( "Lib.A" ).ShouldBeTrue();
        partial.IsExpired( "Lib.A" ).ShouldBeTrue();
        partial.IsExpiring( "Lib.A" ).ShouldBeTrue( "Expired but not cleaned: still alive." );
        partial.IsDead( "Lib.A" ).ShouldBeFalse();
        partial.IsDeprecated( "Lib.B" ).ShouldBeFalse();
        partial.GetExpiration( "Lib.B" ).ShouldBeNull();
        partial.IsWholeRelease.ShouldBeFalse();
        partial.HasExpired.ShouldBeFalse();

        var all = partial.SetEntry( new DeprecationEntry( _future, 30, "Later.", ["Lib.B", "Lib.C"] ) );
        all.IsWholeRelease.ShouldBeTrue();
        all.HasExpired.ShouldBeFalse();

        var whole = all.SetEntry( new DeprecationEntry( _past, 0, "Now." ) );
        whole.Entries.Length.ShouldBe( 3 );
        whole.GetExpiration( "Lib.B" ).ShouldBe( _past );
        whole.HasExpired.ShouldBeTrue();
        whole.IsDeadRelease.ShouldBeFalse( "Not cleaned." );

        // SetEntry replaces the entry that covers the same packages.
        var updated = whole.SetEntry( new DeprecationEntry( _future, 30, "Postponed.", ["Lib.A"] ) );
        updated.Entries.Length.ShouldBe( 3 );
        updated.FindEntry( ["Lib.A"] )!.Reason.ShouldBe( "Postponed." );
        updated.GetExpiration( "Lib.A" ).ShouldBe( _past, "The whole release entry still covers it." );
    }

    /// <summary>
    /// An expired entry is dead once cleaned: the "Cleaned:" line, with the targets that kept the packages ("Kept:").
    /// </summary>
    [Test]
    public void cleaned_entries_are_dead_and_round_trip()
    {
        var cleaned = new DeprecationEntry( _past, 0, "Gone.", ["Lib.A"] ).WithCleaned( _past, ["nuget.org"] );
        cleaned.IsDead.ShouldBeTrue();
        cleaned.IsExpiring.ShouldBeFalse();
        var info = new DeprecatedTagInfo( _content, [cleaned, new DeprecationEntry( _past, 0, "Now." ).WithCleaned( _past )] );
        info.IsDead( "Lib.A" ).ShouldBeTrue();
        info.IsDeadRelease.ShouldBeTrue();
        var text = info.ToString();
        text.ShouldBe( """
            Reason: Gone.
            Expiration: 2020-01-01 (0 days)
            Packages: Lib.A
            Cleaned: 2020-01-01
            Kept: nuget.org
            Reason: Now.
            Expiration: 2020-01-01 (0 days)
            Cleaned: 2020-01-01

            """.ReplaceLineEndings() + _content.ToString() );
        DeprecatedTagInfo.TryParse( text, out var back ).ShouldBeTrue();
        back.Entries.ShouldBe( info.Entries );

        // A cleaned entry that has not expired (its expiration has been postponed) is not dead.
        new DeprecationEntry( _future, 30, "Later." ).WithCleaned( _past ).IsDead.ShouldBeFalse();
    }

    [TestCase( "Reason: R\nExpiration: 2020-01-01 (0 days)\nCleaned: \n1 Consumed Packages: Dep@1.0.0\n3 Produced Packages: Lib.A, Lib.B, Lib.C\n0 Asset Files: \n" )]
    [TestCase( "Reason: R\nExpiration: 2020-01-01 (0 days)\nCleaned: 2020-01-01\nKept: \n1 Consumed Packages: Dep@1.0.0\n3 Produced Packages: Lib.A, Lib.B, Lib.C\n0 Asset Files: \n" )]
    [TestCase( "Reason: R\nExpiration: 2999-01-01 (30 days)\nPackages: \n1 Consumed Packages: Dep@1.0.0\n3 Produced Packages: Lib.A, Lib.B, Lib.C\n0 Asset Files: \n" )]
    [TestCase( "1 Consumed Packages: Dep@1.0.0\n3 Produced Packages: Lib.A, Lib.B, Lib.C\n0 Asset Files: \n" )]
    [TestCase( "Reason: R\nExpiration: 2999-01-01 (-1 days)\n1 Consumed Packages: Dep@1.0.0\n3 Produced Packages: Lib.A, Lib.B, Lib.C\n0 Asset Files: \n" )]
    public void invalid_texts( string text )
    {
        DeprecatedTagInfo.TryParse( text.ReplaceLineEndings(), out _ ).ShouldBeFalse();
    }
}
