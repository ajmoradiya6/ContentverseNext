using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Licensing;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class UnsignedLicenseDocumentTests
{
    [Fact]
    public void Deserializes_plan_and_named_seat_capacity()
    {
        const string json = """
            {
              "licenseVersion": 1,
              "licenseId": "test-license",
              "tenantId": "tenant-a",
              "customerName": "Tenant A",
              "deploymentMode": "OnPremises",
              "issuedAt": "2026-01-01T00:00:00Z",
              "expiresAt": "2027-01-01T00:00:00Z",
              "features": ["repository.documents"],
              "limits": {"users": 50},
              "signature": null,
              "plans": [{
                "planCode": "enterprise",
                "displayName": "Enterprise",
                "description": null,
                "features": ["repository.documents"]
              }],
              "seatPools": [{
                "poolCode": "enterprise-named",
                "displayName": "Enterprise Named Seats",
                "planCode": "enterprise",
                "seatType": "Named",
                "capacity": 50,
                "leaseDurationSeconds": 300
              }]
            }
            """;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());

        var license = JsonSerializer.Deserialize<UnsignedLicenseDocument>(json, options);

        var pool = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<UnsignedLicenseSeatPool>>(license?.SeatPools));
        Assert.Equal(LicenseSeatType.Named, pool.SeatType);
        Assert.Equal(50, pool.Capacity);
        Assert.Equal("enterprise", Assert.Single(license!.Plans!).PlanCode);
    }
}
