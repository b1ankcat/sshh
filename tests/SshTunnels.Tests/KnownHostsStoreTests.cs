using SshTunnels.Services;

namespace SshTunnels.Tests;

public sealed class KnownHostsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "sshh-knownhosts-" + Guid.NewGuid().ToString("N"));

    private string PathFile => Path.Combine(_directory, "known_hosts.json");

    [Fact]
    public void Store_PersistsAndLoadsEntries()
    {
        var store = new KnownHostsStore(PathFile);
        store.Store("Example.COM", 2222, "ssh-ed25519", "SHA256:abc123=");

        Assert.True(store.TryGet("example.com", 2222, out var entry));
        Assert.Equal("ssh-ed25519", entry.KeyType);
        Assert.Equal("SHA256:abc123=", entry.FingerprintSha256);

        var reloaded = new KnownHostsStore(PathFile);
        Assert.Equal(1, reloaded.Count);
        Assert.True(reloaded.TryGet("example.com", 2222, out var persisted));
        Assert.Equal("SHA256:abc123=", persisted.FingerprintSha256);
    }

    [Fact]
    public void Store_UpdatesExistingHostWithoutDuplicating()
    {
        var store = new KnownHostsStore(PathFile);
        store.Store("host", 22, "ssh-ed25519", "SHA256:one");
        store.Store("host", 22, "ssh-rsa", "SHA256:two");

        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet("host", 22, out var entry));
        Assert.Equal("ssh-rsa", entry.KeyType);
        Assert.Equal("SHA256:two", entry.FingerprintSha256);
    }

    [Fact]
    public void RemoveAndClear_UpdateStore()
    {
        var store = new KnownHostsStore(PathFile);
        store.Store("a", 22, "ssh-ed25519", "SHA256:a");
        store.Store("b", 22, "ssh-ed25519", "SHA256:b");

        Assert.True(store.Remove("a", 22));
        Assert.False(store.Remove("a", 22));
        Assert.Equal(1, store.Count);

        store.Clear();
        Assert.Equal(0, store.Count);
        Assert.False(File.Exists(PathFile) && new KnownHostsStore(PathFile).Count > 0);
    }

    [Theory]
    [InlineData("SHA256:abc123", "abc123", true)]
    [InlineData("SHA256:abc123=", "abc123", true)]
    [InlineData("abc123", "ABC123", false)]
    [InlineData("", "abc123", false)]
    public void FingerprintsEqual_NormalizesPrefixAndPadding(string left, string right, bool expected)
    {
        Assert.Equal(expected, KnownHostsStore.FingerprintsEqual(left, right));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
            // 忽略清理失败。
        }
    }
}
