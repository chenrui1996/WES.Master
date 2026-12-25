using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Wes.Modules.Tests;

public sealed partial class NotificationsHttpTests
{
    [Fact]
    [Trait("CaseId", "TC-T14-ANNOUNCEMENT-BROWSER-01")]
    public async Task AnnouncementActualHttpsMySqlBrowserRecoversPublicationAndRetainsWithdrawal()
    {
        await AnnouncementGrants();
        Guid department;
        await using (var platform = Platform()) department = (await platform.Departments.SingleAsync()).Id;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "WES.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root.FullName, "clients", "ops-web");
        Assert.True(File.Exists(Path.Combine(web, "dist", "index.html")), "Build the reviewed client before browser validation.");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddIpAddress(IPAddress.Loopback); names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), password: null);
        await using var server = new Factory(_connection, _key, _clock, false, Path.Combine(web, "dist"), announcements: true);
        server.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate)));
        server.StartServer();
        var address = Assert.Single(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var handler = new HttpClientHandler
        { ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint };
        using var probe = new HttpClient(handler);
        Assert.Equal(HttpStatusCode.OK, (await probe.GetAsync(address + "/health/live")).StatusCode);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = web,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add(Path.Combine(web, "node_modules", "@playwright", "test", "cli.js"));
        start.ArgumentList.Add("test"); start.ArgumentList.Add("announcements.spec.ts"); start.ArgumentList.Add("--config=playwright.config.ts");
        start.Environment["WES_E2E_URL"] = address; start.Environment["WES_E2E_TENANT"] = _tenant.ToString("D");
        start.Environment["WES_E2E_ANNOUNCEMENT_FIXTURE"] = "1";
        start.Environment["WES_E2E_ANNOUNCEMENT_DEPARTMENT"] = department.ToString("D");
        start.Environment["WES_E2E_ANNOUNCEMENT_USER"] = _actor.ToString("D");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        Assert.True(process.ExitCode == 0, await output + Environment.NewLine + await errors);
        await using var notifications = Notifications();
        var tenant = _tenant.ToString("D");
        Assert.Equal("Withdrawn", await notifications.Database.SqlQuery<string>(
            $"SELECT State AS Value FROM ntf_announcements WHERE TenantId={tenant}").SingleAsync());
        Assert.Equal(3, await notifications.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM ntf_announcement_operations WHERE TenantId={tenant}").SingleAsync());
        Assert.Equal(3, await notifications.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM ntf_announcement_audits WHERE TenantId={tenant}").SingleAsync());
    }
}
