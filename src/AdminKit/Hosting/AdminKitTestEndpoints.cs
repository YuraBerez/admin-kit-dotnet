using Microsoft.AspNetCore.Routing;

namespace AdminKit.Hosting;

/// <summary>
/// Test hook: the test host registers it to map probe endpoints inside the branch. Not used in
/// production code.
/// </summary>
internal sealed class AdminKitTestEndpoints(Action<IEndpointRouteBuilder> map)
{
    public void Map(IEndpointRouteBuilder endpoints) => map(endpoints);
}
