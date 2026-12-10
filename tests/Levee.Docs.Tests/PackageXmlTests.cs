using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Levee.Docs.Tests;

/// <summary>A page's package XML is pasted as it stands: it parses, and pins the version Levee builds against.</summary>
public sealed class PackageXmlTests
{
    [Fact]
    public void The_inbound_pages_package_xml_parses_and_pins_the_Oxbow_that_Levee_Oxbow_takes()
    {
        var fence = Assert.Single(Regex.Matches(Repo.Read("docs/inbound.md"), "```xml\n(.*?)```", RegexOptions.Singleline)).Groups[1].Value;
        // A comment holding "--", or a placeholder in an attribute, fails here as it fails MSBuild.
        var pasted = XElement.Parse($"<Project>{fence}</Project>");
        var props = XElement.Parse(Repo.Read("Directory.Packages.props")).Descendants("PackageVersion").ToList();
        string? Version(IEnumerable<XElement> versions, string package) =>
            (string?)versions.Single(v => (string?)v.Attribute("Include") == package).Attribute("Version");

        var shown = Version(pasted.Elements("PackageVersion"), "Oxbow.DataProtection");

        Assert.Equal(Version(props, "Oxbow"), shown);
        Assert.Equal(Version(props, "Oxbow.DataProtection"), shown);
    }
}
