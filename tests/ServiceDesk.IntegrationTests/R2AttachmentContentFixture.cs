using System.Text;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using ServiceDesk.Platform.Options;
using Xunit;

namespace ServiceDesk.IntegrationTests;

[CollectionDefinition("Attachment scanning resource", DisableParallelization = true)]
public sealed class AttachmentContentCollection;

public sealed class R2AttachmentContentFixture : IAsyncLifetime
{
    private IContainer? _clam;

    public R2Options Options { get; private set; } = new();
    public string Endpoint => Options.Endpoint;
    public string Bucket => Options.Bucket;
    public string ScannerHost { get; private set; } = string.Empty;
    public int ScannerPort { get; private set; }
    public AmazonS3Client Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Options = R2TestConfiguration.LoadFromEnvironment();
        Client = new AmazonS3Client(
            Options.AccessKeyId,
            Options.SecretAccessKey,
            new AmazonS3Config
            {
                ServiceURL = Options.Endpoint,
                AuthenticationRegion = "auto",
                ForcePathStyle = true
            });

        try
        {
            var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../config/clamav/clamd.conf"));
            var clamdConfig = Encoding.UTF8.GetBytes(
                File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Replace("\r", "\n"));
            _clam = new ContainerBuilder("clamav/clamav@sha256:64e30c0bf976198024deb3dc6d5cfe2485fb969c0f73549ba0fdb364b9469614")
                .WithEnvironment("CLAMAV_NO_FRESHCLAMD", "true")
                .WithResourceMapping(clamdConfig, "/etc/clamav/clamd.conf")
                .WithPortBinding(3310, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(3310, wait => wait.WithTimeout(TimeSpan.FromMinutes(3))))
                .Build();
            await _clam.StartAsync();
            ScannerHost = _clam.Hostname;
            ScannerPort = _clam.GetMappedPublicPort(3310);
        }
        catch
        {
            try
            {
                Client.Dispose();
            }
            finally
            {
                if (_clam is not null)
                {
                    await _clam.DisposeAsync();
                }
            }
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        try
        {
            Client?.Dispose();
        }
        finally
        {
            if (_clam is not null)
            {
                await _clam.DisposeAsync();
            }
        }
    }
}
