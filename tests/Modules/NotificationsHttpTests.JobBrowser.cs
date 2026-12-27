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
    public async Task JobsActualHttpsMySqlBrowserRecoversOriginalTriggerAndProcessesOneExecution()
    {
        await JobGrants();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "WES.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root.FullName, "clients", "ops-web");
        Assert.True(File.Exists(Path.Combine(web, "dist", "index.html")));
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddIpAddress(IPAddress.Loopback); names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), password: null);
        await using var server = new Factory(_connection, _key, _clock, false, Path.Combine(web, "dist"), jobs: true, diagnostic: true);
        server.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate)));
        server.StartServer();
        var address = Assert.Single(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint };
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
        start.ArgumentList.Add("test"); start.ArgumentList.Add("jobs.spec.ts"); start.ArgumentList.Add("--config=playwright.config.ts");
        var verification = Environment.GetEnvironmentVariable("WES_JOBS_VERIFICATION_DIR");
        if (!string.IsNullOrEmpty(verification))
        {
            Directory.CreateDirectory(verification);
            start.ArgumentList.Add("--output=" + Path.Combine(verification, "browser"));
        }
        start.Environment["WES_E2E_URL"] = address; start.Environment["WES_E2E_TENANT"] = _tenant.ToString("D"); start.Environment["WES_E2E_JOBS_FIXTURE"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        if (!string.IsNullOrEmpty(verification))
            await File.WriteAllTextAsync(Path.Combine(verification, "jobs-playwright.log"), await output + Environment.NewLine + await errors, Encoding.UTF8);
        Assert.True(process.ExitCode == 0, await output + Environment.NewLine + await errors);
        await using var owner = Notifications();
        var tenant = _tenant.ToString("D");
        Assert.Equal("Completed", await owner.Database.SqlQuery<string>($"SELECT State AS Value FROM ntf_job_executions WHERE TenantId={tenant}").SingleAsync());
        Assert.Equal(3, await owner.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ntf_job_operations WHERE TenantId={tenant}").SingleAsync());
        Assert.Equal(4, await owner.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ntf_job_audits WHERE TenantId={tenant}").SingleAsync());
    }
}
