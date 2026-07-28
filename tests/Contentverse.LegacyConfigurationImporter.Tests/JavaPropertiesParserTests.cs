namespace Contentverse.LegacyConfigurationImporter.Tests;

public sealed class JavaPropertiesParserTests
{
    [Fact]
    public void Parse_HandlesCommentsEscapesContinuationAndDuplicateKeys()
    {
        var properties = JavaPropertiesParser.Parse(new[]
        {
            "# comment",
            "service\\:name = https\\://localhost:5040",
            "message=first\\",
            "  second",
            "unicode=Content\\u0076erse",
            "duplicate=old",
            "duplicate=new"
        });

        Assert.Equal("https://localhost:5040", properties["service:name"]);
        Assert.Equal("firstsecond", properties["message"]);
        Assert.Equal("Contentverse", properties["unicode"]);
        Assert.Equal("new", properties["duplicate"]);
    }
}
