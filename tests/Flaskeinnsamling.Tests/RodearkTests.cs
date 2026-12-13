namespace Flaskeinnsamling.Tests;

[Collection(ApiCollection.Name)]
public sealed class RodearkTests(ApiFixture fx)
{
    private const string Url = $"/api/seasons/{ApiFixture.SeasonId}/rodeark.pdf";

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task Rodeark_WithoutValidKey_Returns401(string? key)
    {
        using var response = await fx.Client.SendAsync(fx.Request(HttpMethod.Get, Url, key: key));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Rodeark_WithAdminKey_ReturnsPdf()
    {
        using var response = await fx.Client.SendAsync(fx.Request(HttpMethod.Get, Url, key: fx.AdminKey));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"rodeark-{ApiFixture.SeasonId}.pdf", response.Content.Headers.ContentDisposition?.FileName);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-"u8.ToArray(), bytes.Take(5).ToArray());
    }

    [Fact]
    public async Task Rodeark_InColor_ReturnsPdf()
    {
        using var response = await fx.Client.SendAsync(fx.Request(HttpMethod.Get, Url + "?color=true", key: fx.AdminKey));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-"u8.ToArray(), bytes.Take(5).ToArray());
    }

    [Fact]
    public async Task Rodeark_InvalidColor_Returns400()
    {
        using var response = await fx.Client.SendAsync(fx.Request(HttpMethod.Get, Url + "?color=rainbow", key: fx.AdminKey));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Rodeark_UnknownSeason_Returns404()
    {
        using var response = await fx.Client.SendAsync(fx.Request(HttpMethod.Get, "/api/seasons/2098-99/rodeark.pdf", key: fx.AdminKey));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
