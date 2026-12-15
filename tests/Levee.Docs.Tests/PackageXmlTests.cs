using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Levee.Docs.Tests;

/// <summary>A page's package XML is pasted as it stands: it parses, and names nothing a Levee package brings itself.</summary>
public sealed class PackageXmlTests
{
    [Fact]
    public void The_inbound_pages_package_xml_parses_and_leaves_the_args_protectors_package_to_Levee_Inbound()
    {
        var fence = Assert.Single(Regex.Matches(Repo.Read("docs/inbound.md"), "```xml\n(.*?)```", RegexOptions.Singleline)).Groups[1].Value;
        // A comment holding "--", or a placeholder in an attribute, fails here as it fails MSBuild.
        var pasted = XElement.Parse($"<Project>{fence}</Project>");
        var inbound = XElement.Parse(Repo.Read("src/Levee.Inbound/Levee.Inbound.csproj")).Descendants("PackageReference");

        Assert.Equal(["Levee.Inbound", "Levee.Inbound.Host"], pasted.Elements("PackageReference").Select(r => (string?)r.Attribute("Include")));
        Assert.Empty(pasted.Elements("PackageVersion"));
        Assert.Contains(inbound, r => (string?)r.Attribute("Include") == "Oxbow.DataProtection" && r.Attribute("PrivateAssets") is null);
    }
}
