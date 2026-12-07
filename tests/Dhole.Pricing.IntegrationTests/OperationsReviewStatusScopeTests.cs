using System.Security.Claims;
using Dhole.Pricing.Api.Endpoints;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class OperationsReviewStatusScopeTests
{
    private static ClaimsPrincipal Principal(params Claim[] claims) => new(new ClaimsIdentity(
        new[] { new Claim("sub", Guid.NewGuid().ToString()) }.Concat(claims), "test"));

    [TestMethod]
    public void StatusRequiresExplicitScopeAndUnambiguousCompany()
    {
        var company = Guid.NewGuid();
        var scope = new Claim("scope", "pricing.operations-review.status.read");
        var tenant = new Claim("company_id", company.ToString());
        Assert.AreEqual<Guid?>(company, OperationsPricingReviewEndpoints.ReviewStatusCompany(Principal(scope, tenant)));
        Assert.IsNull(OperationsPricingReviewEndpoints.ReviewStatusCompany(Principal(scope)));
        Assert.IsNull(OperationsPricingReviewEndpoints.ReviewStatusCompany(Principal(tenant, new Claim("scope", "pricing.rate.update"))));
        Assert.IsNull(OperationsPricingReviewEndpoints.ReviewStatusCompany(Principal(scope, tenant, new Claim("tenant_id", Guid.NewGuid().ToString()))));
        Assert.IsNull(OperationsPricingReviewEndpoints.ReviewStatusCompany(new ClaimsPrincipal(new ClaimsIdentity(new[] { scope, tenant }))));
    }
}
