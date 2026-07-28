using Contentverse.AllZipImporter;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Infrastructure.Storage.Tests;

public sealed class LegacyArtifactClassifierTests
{
    [Theory]
    [InlineData("1.vw", DocumentArtifactType.Page, 1)]
    [InlineData("24.tw", DocumentArtifactType.Thumbnail, 24)]
    [InlineData("1A.xml", DocumentArtifactType.Annotation, 1)]
    [InlineData("Pagesinfo.xml", DocumentArtifactType.PageMetadata, null)]
    public void RecognizesLegacyArtifacts(string name, DocumentArtifactType expectedType, int? pageNumber)
    {
        var result = LegacyArtifactClassifier.Classify(name);
        Assert.Equal(expectedType, result.ArtifactType);
        Assert.Equal(pageNumber, result.PageNumber);
        Assert.False(result.Skip);
    }

    [Fact]
    public void DoesNotImportLegacyEncryptionMarker()
    {
        var result = LegacyArtifactClassifier.Classify("cripjed.txt");
        Assert.True(result.Skip);
    }
}
