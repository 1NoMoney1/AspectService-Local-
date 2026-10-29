using System.Net;

namespace AspectService.API.Tests;

public class DashboardApiTests
{
    [Fact]
    public async Task Dashboard_IsServed_AndLinkedFromSwagger()
    {
        await using var api = new ApiFactory();
        var client = api.CreateClient(new() { AllowAutoRedirect = false });

        var page = await client.GetAsync("/dashboard.html");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("графики параметров", html);
        Assert.Contains("api/simulators", html);

        var shortcut = await client.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, shortcut.StatusCode);
        Assert.Equal("/dashboard.html", shortcut.Headers.Location?.OriginalString);

        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("/dashboard.html", swagger);
    }
}
