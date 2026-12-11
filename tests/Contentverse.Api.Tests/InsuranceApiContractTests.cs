using Contentverse.Api;
using Contentverse.Modules.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class InsuranceApiContractTests
{
    private static readonly IReadOnlySet<(string Method, string Path)> ExpectedOperations =
        new HashSet<(string, string)>
        {
            ("GET", "/admin/integrations/insurance-connectors/contract"),
            ("GET", "/admin/integrations/insurance-connectors/contract/schema"),
            ("GET", "/admin/integrations/insurance-connectors/adapters"),
            ("GET", "/admin/integrations/insurance-connectors/adapters/compliance-assessments"),
            ("PUT", "/admin/integrations/insurance-connectors/adapters/{adapterId}"),
            ("GET", "/admin/integrations/insurance-connectors/adapters/{adapterId}/events"),
            ("POST", "/admin/integrations/insurance-connectors/adapters/{adapterId}/conformance-sessions"),
            ("POST", "/admin/integrations/insurance-connectors/adapters/{adapterId}/certify"),
            ("POST", "/admin/integrations/insurance-connectors/adapters/{adapterId}/activate"),
            ("POST", "/admin/integrations/insurance-connectors/adapters/{adapterId}/suspend"),
            ("GET", "/admin/integrations/insurance-connectors/conformance-sessions"),
            ("GET", "/admin/integrations/insurance-connectors/conformance-sessions/{sessionId}"),
            ("GET", "/admin/integrations/insurance-connectors/conformance-sessions/{sessionId}/events"),
            ("POST", "/admin/integrations/insurance-connectors/conformance-sessions/{sessionId}/cancel"),
            ("POST", "/admin/integrations/insurance-connectors/conformance-jobs/claim"),
            ("POST", "/admin/integrations/insurance-connectors/conformance-jobs/{jobId}/complete"),
            ("POST", "/admin/integrations/insurance-connectors/conformance/reference/run"),
            ("POST", "/admin/integrations/insurance-connectors/reference-sandbox/provision"),
            ("POST", "/admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/claim"),
            ("POST", "/admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/{jobId}/complete"),
            ("GET", "/admin/integrations/insurance-claim-decisions/policies"),
            ("PUT", "/admin/integrations/insurance-claim-decisions/policies/{policyId}/draft"),
            ("GET", "/admin/integrations/insurance-claim-decisions/policies/{policyId}/events"),
            ("POST", "/admin/integrations/insurance-claim-decisions/policies/{policyId}/activate"),
            ("POST", "/admin/integrations/insurance-claim-decisions/policies/{policyId}/archive"),
            ("POST", "/admin/integrations/insurance-claim-decisions/evaluate"),
            ("GET", "/admin/integrations/insurance-claim-decisions/decisions")
        };

    [Fact]
    public void Reference_sandbox_accepts_the_bound_external_subject_after_canonicalization()
    {
        var user = new ApplicationUser(
            Guid.NewGuid().ToString(), "tenant-1", "Sandbox agent", "agent@example.test", true,
            new HashSet<string>(), new HashSet<string>(),
            new HashSet<ExternalIdentity>
            {
                new("keycloak", "oauth-subject", "sandbox-agent", "agent@example.test")
            });

        Assert.True(InsuranceConnectorEndpoints.MatchesConnectorSubject(user, "oauth-subject"));
        Assert.True(InsuranceConnectorEndpoints.MatchesConnectorSubject(user, user.UserId));
        Assert.False(InsuranceConnectorEndpoints.MatchesConnectorSubject(user, "another-subject"));
    }

    [Fact]
    public async Task Implementation_maps_the_exact_bearer_secured_insurance_contract()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Mode"] = "Keycloak"
        });
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.MapInsuranceConnectorEndpoints(builder.Configuration);
        app.MapInsuranceClaimDecisionEndpoints(builder.Configuration);

        var endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        var actual = endpoints.SelectMany(endpoint =>
                endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods
                    .Select(method => (Method: method,
                        Path: NormalizePath(endpoint.RoutePattern.RawText!))) ?? [])
            .ToHashSet();

        Assert.Equal(ExpectedOperations.OrderBy(value => value.Path).ThenBy(value => value.Method),
            actual.OrderBy(value => value.Path).ThenBy(value => value.Method));
        Assert.All(endpoints, endpoint =>
            Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>()));
    }

    [Fact]
    public void OpenApi_matches_every_insurance_operation_and_security_boundary()
    {
        var lines = File.ReadAllLines(OpenApiPath());
        var documented = ReadInsuranceOperations(lines);

        Assert.Equal(ExpectedOperations.OrderBy(value => value.Path).ThenBy(value => value.Method),
            documented.Keys.OrderBy(value => value.Path).ThenBy(value => value.Method));
        foreach (var operation in documented)
        {
            Assert.Contains(operation.Value, line =>
                line.Trim() == "security: [{ bearerAuth: [] }]");
            Assert.Contains(operation.Value, line => line.TrimStart().StartsWith(
                "'403':", StringComparison.Ordinal));
        }
    }

    private static Dictionary<(string Method, string Path), IReadOnlyList<string>>
        ReadInsuranceOperations(IReadOnlyList<string> lines)
    {
        var result = new Dictionary<(string, string), IReadOnlyList<string>>();
        string? path = null;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.StartsWith("  /", StringComparison.Ordinal) && line.EndsWith(':'))
            {
                path = line.Trim()[..^1];
                continue;
            }
            if (path is null || !path.StartsWith(
                    "/admin/integrations/insurance-", StringComparison.Ordinal)
                || !TryMethod(line, out var method)) continue;
            var block = new List<string>();
            for (var blockIndex = index + 1; blockIndex < lines.Count; blockIndex++)
            {
                var candidate = lines[blockIndex];
                if (candidate.StartsWith("  /", StringComparison.Ordinal)
                    || TryMethod(candidate, out _)) break;
                block.Add(candidate);
            }
            result.Add((method, path), block);
        }
        return result;
    }

    private static bool TryMethod(string line, out string method)
    {
        method = line.Trim() switch
        {
            "get:" => "GET",
            "post:" => "POST",
            "put:" => "PUT",
            "patch:" => "PATCH",
            "delete:" => "DELETE",
            _ => string.Empty
        };
        return line.StartsWith("    ", StringComparison.Ordinal)
            && !line.StartsWith("      ", StringComparison.Ordinal)
            && method.Length > 0;
    }

    private static string NormalizePath(string path) => path
        .Replace(":guid}", "}", StringComparison.Ordinal);

    private static string OpenApiPath()
    {
        static DirectoryInfo? FindRoot(DirectoryInfo? directory)
        {
            while (directory is not null
                   && !File.Exists(Path.Combine(directory.FullName, "ContentverseNext.sln")))
                directory = directory.Parent;
            return directory;
        }

        var root = FindRoot(new DirectoryInfo(Directory.GetCurrentDirectory()))
            ?? FindRoot(new DirectoryInfo(AppContext.BaseDirectory));
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "docs", "openapi-unified-document-workflow.yaml");
    }
}
