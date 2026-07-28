using Contentverse.Modules.Configuration;

namespace Contentverse.LegacyConfigurationImporter.Tests;

public sealed class LegacyConfigurationMapperTests
{
    [Fact]
    public void Map_ExcludesCredentialsWithoutReturningTheirValue()
    {
        var result = LegacyConfigurationMapper.Map("AccessSecretKey", "must-not-appear", ConfigurationScope.Deployment);

        Assert.Equal(MappingStatus.SecretReferenceRequired, result.Status);
        Assert.Null(result.Value);
        Assert.DoesNotContain("must-not-appear", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_ConvertsLegacyViewerVendorToProviderNeutralMode()
    {
        var result = LegacyConfigurationMapper.Map("PDFViewingOption", "Syncfusion Advanced Viewer", ConfigurationScope.Tenant);

        Assert.Equal(MappingStatus.Mapped, result.Status);
        Assert.Equal("Lightweight", result.Value!.Value.GetString());
    }

    [Fact]
    public void Map_RejectsDeploymentSettingAtTenantScope()
    {
        var result = LegacyConfigurationMapper.Map("dockerPdfUrl", "http://pdf:8080", ConfigurationScope.Tenant);

        Assert.Equal(MappingStatus.ScopeNotAllowed, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Map_ConvertsLegacyBoolean()
    {
        var result = LegacyConfigurationMapper.Map("enableCaptcha", "1", ConfigurationScope.Tenant);

        Assert.Equal(MappingStatus.Mapped, result.Status);
        Assert.True(result.Value!.Value.GetBoolean());
    }
}
