using System.Net;
using System.Net.Sockets;
using System.Text;
using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Tests;

/// <summary>Runs only against a real installed service. CI sets the variable after running the setup program.</summary>
public sealed class InstalledServiceFactAttribute : FactAttribute
{
    public InstalledServiceFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("DDNSWINDOWS_TEST_INSTALLED_SERVICE") != "1")
        {
            Skip = "Needs an installed service and DDNSWINDOWS_TEST_INSTALLED_SERVICE=1.";
        }
    }
}

public class InstalledServiceTests
{
    [InstalledServiceFact]
    public async Task The_installed_service_updates_a_record()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var server = new FakeDynDnsServer();
        var client = new IpcClient(AppInfo.PipeName, ServiceProcess.Verify);
        Assert.True((await client.GetStatusAsync()).CanManage);

        var account = await client.SaveAccountAsync(new AccountView
        {
            Name = "Local test",
            ProviderId = "dyndns2",
            Settings = new Dictionary<string, string> { ["server"] = server.Url, ["username"] = "sam", ["ipv6Parameter"] = "myip" },
            NewSecrets = new Dictionary<string, string> { ["password"] = "hunter2" },
        });
        var record = await client.SaveRecordAsync(new RecordConfig { AccountId = account, Hostname = "home.example.com" });
        try
        {
            var request = await server.Request.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Contains("hostname=home.example.com&myip=", request);
            Assert.Contains("Authorization: Basic " + Convert.ToBase64String("sam:hunter2"u8), request);
            Assert.Contains("User-Agent: DdnsWindows/", request);

            RecordTypeStatus status;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            do
            {
                await Task.Delay(200);
                status = (await client.GetStatusAsync()).Records.Single(r => r.Id == record).Types[0];
            }
            while (status.Health == RecordHealth.Pending && DateTime.UtcNow < deadline);

            Assert.Equal(RecordHealth.Ok, status.Health);
            Assert.Contains("myip=" + status.Address, request);

            // The test runs as an administrator, who may read the file, but must not find the password in it.
            Assert.DoesNotContain("hunter2", File.ReadAllText(Path.Combine(AppInfo.DataDirectory, "config.json")));
        }
        finally
        {
            await client.DeleteRecordAsync(record);
            await client.DeleteAccountAsync(account);
        }
    }

    private sealed class FakeDynDnsServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public FakeDynDnsServer()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/nic/update";
            Request = AnswerAsync();
        }

        public string Url { get; }

        /// <summary>The first request, as text.</summary>
        public Task<string> Request { get; }

        public void Dispose() => _listener.Dispose();

        private async Task<string> AnswerAsync()
        {
            using var connection = await _listener.AcceptTcpClientAsync();
            var stream = connection.GetStream();
            var request = new StringBuilder();
            var buffer = new byte[4096];
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                {
                    break;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\ngood"u8.ToArray());
            return request.ToString();
        }
    }
}
