using System.Net;
using DdnsWindows.Core.Updates;

namespace DdnsWindows.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("0.1.0", "v0.2.0", true)]
    [InlineData("1.9.0", "v1.10.0", true)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("1.3.0", "v1.2.9", false)]
    [InlineData("1.2.0-beta.2", "v1.2.0", true)]
    [InlineData("1.2.0", "v1.2.0-beta.2", false)]
    [InlineData("1.2.0-beta.2", "v1.2.0-beta.10", true)]
    public async Task Versions_are_compared_by_number(string current, string tag, bool newer)
    {
        var http = FakeHttp.Returning($$"""{"tag_name":"{{tag}}","html_url":"https://evil.example/"}""");
        var result = await new UpdateChecker(http.Client, current).CheckAsync();
        Assert.Equal(newer, result.IsNewer);
        Assert.Equal("https://github.com/inanbd/DdnsWindows/releases/tag/" + tag, result.Url);
        Assert.Equal("https://api.github.com/repos/inanbd/DdnsWindows/releases/latest", http.Last.Url);
    }

    [Fact]
    public async Task A_project_without_releases_is_not_an_error()
    {
        var result = await new UpdateChecker(FakeHttp.Returning("{}", HttpStatusCode.NotFound).Client, "0.1.0").CheckAsync();
        Assert.Null(result.Latest);
        Assert.False(result.IsNewer);
    }

    [Theory]
    [InlineData("{}", HttpStatusCode.Forbidden, "limiting")]
    [InlineData("{}", HttpStatusCode.BadGateway, "502")]
    [InlineData("<html>", HttpStatusCode.OK, "understood")]
    [InlineData("""{"tag_name":"nightly"}""", HttpStatusCode.OK, "no version number")]
    public async Task Failures_are_explained(string body, HttpStatusCode status, string expected)
    {
        var checker = new UpdateChecker(FakeHttp.Returning(body, status).Client, "0.1.0");
        Assert.Contains(expected, (await Assert.ThrowsAsync<UpdateCheckException>(() => checker.CheckAsync())).Message);
    }
}
