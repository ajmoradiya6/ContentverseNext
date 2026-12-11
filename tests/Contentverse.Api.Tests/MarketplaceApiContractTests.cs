using Contentverse.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class MarketplaceApiContractTests
{
    private static readonly IReadOnlySet<(string Method, string Path)> ExpectedOperations =
        new HashSet<(string, string)>
        {
            ("GET", "/admin/marketplace/packs"),
            ("GET", "/admin/marketplace/packs/{packCode}"),
            ("GET", "/admin/marketplace/packs/{packCode}/setup-preview"),
            ("GET", "/admin/marketplace/packs/{packCode}/compatible-connections"),
            ("POST", "/admin/marketplace/packs/{packCode}/install"),
            ("GET", "/admin/marketplace/installations"),
            ("GET", "/admin/marketplace/resources/generation-templates"),
            ("GET", "/admin/marketplace/installations/{installationId}"),
            ("GET", "/admin/marketplace/installations/{installationId}/setup-plan"),
            ("GET", "/admin/marketplace/installations/{installationId}/update-preview"),
            ("PUT", "/admin/marketplace/installations/{installationId}/configuration"),
            ("POST", "/admin/marketplace/installations/{installationId}/update"),
            ("POST", "/admin/marketplace/installations/{installationId}/workflows"),
            ("POST", "/admin/marketplace/installations/{installationId}/archive")
        };

    [Fact]
    public async Task Implementation_maps_the_exact_bearer_secured_marketplace_contract()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Mode"] = "Keycloak"
        });
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.MapMarketplaceEndpoints(builder.Configuration);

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
    public void OpenApi_matches_every_marketplace_operation_and_security_boundary()
    {
        var lines = File.ReadAllLines(OpenApiPath());
        var documented = ReadMarketplaceOperations(lines);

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

    [Fact]
    public void OpenApi_has_no_unresolved_local_schema_parameter_or_response_references()
    {
        var lines = File.ReadAllLines(OpenApiPath());
        var definitions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["schemas"] = new(StringComparer.Ordinal),
            ["parameters"] = new(StringComparer.Ordinal),
            ["responses"] = new(StringComparer.Ordinal)
        };
        string? section = null;
        foreach (var line in lines)
        {
            var sectionMatch = System.Text.RegularExpressions.Regex.Match(line,
                "^  (schemas|parameters|responses):$");
            if (sectionMatch.Success)
            {
                section = sectionMatch.Groups[1].Value;
                continue;
            }
            if (line.StartsWith("  ", StringComparison.Ordinal)
                && !line.StartsWith("    ", StringComparison.Ordinal))
            {
                section = null;
                continue;
            }
            if (section is null) continue;
            var definitionMatch = System.Text.RegularExpressions.Regex.Match(line,
                "^    ([A-Za-z][A-Za-z0-9]+):");
            if (definitionMatch.Success)
                definitions[section].Add(definitionMatch.Groups[1].Value);
        }

        var missing = new List<string>();
        foreach (var line in lines)
        {
            foreach (System.Text.RegularExpressions.Match reference in
                     System.Text.RegularExpressions.Regex.Matches(line,
                         "#/components/(schemas|parameters|responses)/([A-Za-z][A-Za-z0-9]+)"))
            {
                var kind = reference.Groups[1].Value;
                var name = reference.Groups[2].Value;
                if (!definitions[kind].Contains(name)) missing.Add($"{kind}/{name}");
            }
        }

        Assert.Empty(missing.Distinct(StringComparer.Ordinal));
    }

    private static Dictionary<(string Method, string Path), IReadOnlyList<string>>
        ReadMarketplaceOperations(IReadOnlyList<string> lines)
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
            if (path is null || !path.StartsWith("/admin/marketplace/", StringComparison.Ordinal)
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
