using System.Net;
using System.Net.NetworkInformation;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Network;
using Microsoft.Extensions.Logging.Abstractions;

namespace DdnsWindows.Tests;

public class NetworkTests
{
    /// <summary>Gives each service its own answer, in the order they are asked. Null means the service is down.</summary>
    private static async Task<(string? Address, int Asked)> Detect(string? lastKnown, params string?[] answers)
    {
        var asked = 0;
        var http = new FakeHttp(_ => asked < answers.Length && answers[asked++] is { } answer
            ? FakeHttp.Reply(answer)
            : throw new HttpRequestException("down"));
        var detector = new WebAddressDetector(http.Client, http.Client, NullLogger<WebAddressDetector>.Instance);
        var (address, problem) = await detector.DetectAsync(RecordType.A, lastKnown is null ? null : IPAddress.Parse(lastKnown), default);
        return (address?.ToString() ?? problem, http.Requests.Count);
    }

    [Fact]
    public async Task An_unchanged_address_needs_only_one_service() =>
        Assert.Equal(("8.8.8.8", 1), await Detect("8.8.8.8", "8.8.8.8"));

    [Fact]
    public async Task A_new_address_needs_a_second_opinion()
    {
        Assert.Equal(("8.8.4.4", 2), await Detect("8.8.8.8", "8.8.4.4", "8.8.4.4\n"));
        Assert.Equal(("8.8.8.8", 2), await Detect("8.8.8.8", "9.9.9.9", "8.8.8.8"));
        Assert.Equal(("8.8.4.4", 3), await Detect("8.8.8.8", "9.9.9.9", "8.8.4.4", "8.8.4.4"));
    }

    [Fact]
    public async Task Unusable_answers_are_skipped()
    {
        Assert.Equal(("8.8.4.4", 4), await Detect(null, null, "<html>", "192.168.1.1", "8.8.4.4"));
        Assert.Equal((null, 4), await Detect(null, null, null, null, null));
    }

    [Fact]
    public async Task Services_that_disagree_are_reported()
    {
        var (problem, asked) = await Detect(null, "8.8.4.4", "8.8.8.8", "9.9.9.9", "1.1.1.1");
        Assert.Contains("different addresses", problem);
        Assert.Equal(4, asked);
    }

    private sealed class BrokenAdapters : ILocalIPv6Addresses
    {
        public IReadOnlyList<LocalAddress> GetAll() => throw new NetworkInformationException(50);
    }

    [Fact]
    public async Task Unreadable_network_adapters_do_not_stop_detection()
    {
        var http = FakeHttp.Returning("2a00:1450::1");
        var detector = new AddressDetector(
            new WebAddressDetector(http.Client, http.Client, NullLogger<WebAddressDetector>.Instance), new BrokenAdapters(), NullLogger<AddressDetector>.Instance);
        Assert.Equal("2a00:1450::1", (await detector.DetectAsync(RecordType.AAAA, null, new AppSettings(), default)).Address?.ToString());
    }

    [Fact]
    public void Reads_the_cloudflare_trace_format()
    {
        Assert.Equal("8.8.4.4", WebAddressDetector.Parse("fl=1\nh=1.1.1.1\nip=8.8.4.4\nts=1\n", RecordType.A)?.ToString());
        Assert.Null(WebAddressDetector.Parse("ip=2a00:1450::1", RecordType.A));
        Assert.Equal("2a00:1450::1", WebAddressDetector.Parse("ip=2a00:1450::1", RecordType.AAAA)?.ToString());
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("10.1.2.3", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("172.31.0.1", false)]
    [InlineData("240.0.0.1", false)]
    [InlineData("2a00:1450::1", true)]
    [InlineData("2001:4860:4860::8888", true)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::1", false)]
    [InlineData("2001:db8::1", false)]
    public void Recognises_public_addresses(string address, bool expected) =>
        Assert.Equal(expected, AddressRules.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Prefers_a_stable_ipv6_address_and_sticks_to_it()
    {
        static LocalAddress Make(string address, bool temporary = false, bool usable = true, bool gateway = true) =>
            new(IPAddress.Parse(address), temporary, usable, gateway);

        LocalAddress[] all =
        [
            Make("fe80::1"), Make("fd00::1"), Make("2a00::bad1", temporary: true), Make("2a00::bad2", usable: false),
            Make("2a00::bad3", gateway: false), Make("2a00::1"), Make("2a00::2"),
        ];
        Assert.Equal("2a00::1", AddressDetector.ChooseStable(all, null)?.ToString());
        Assert.Equal("2a00::2", AddressDetector.ChooseStable(all, IPAddress.Parse("2a00::2"))?.ToString());
        Assert.Equal("2a00::1", AddressDetector.ChooseStable(all, IPAddress.Parse("2a00::9"))?.ToString());
        Assert.Null(AddressDetector.ChooseStable(all[..5], null));
    }
}
