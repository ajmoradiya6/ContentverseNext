using Contentverse.Api;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class WorkflowAttachmentPolicyTests
{
    [Theory]
    [InlineData(true, "application/pdf", true)]
    [InlineData(true, "image/png", true)]
    [InlineData(false, "application/pdf", false)]
    [InlineData(false, "application/vnd.contentverse.compound-document+json", false)]
    [InlineData(null, "application/pdf", false)]
    [InlineData(null, "application/vnd.contentverse.compound-document+json", true)]
    public void Document_type_policy_takes_precedence_over_current_file_count(
        bool? allowsMultiple, string contentType, bool expected)
        => Assert.Equal(expected, WorkflowAttachmentPolicy.AllowsSupportingFiles(allowsMultiple, contentType));
}
