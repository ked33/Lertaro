using System.Runtime.InteropServices;
using Lertaro.App.Helpers;

namespace Lertaro.App.Tests.Helpers;

[TestClass]
public sealed class ClipboardTextHelperTests
{
    private static ExternalException Busy() => new("Busy", unchecked((int)0x800401D0));

    [TestMethod]
    public async Task WriteWithRetryAsync_TemporaryContention_RetriesOnlyUntilSuccess()
    {
        var attempts = 0;
        await ClipboardTextHelper.WriteWithRetryAsync(() =>
        {
            if (++attempts < 3) throw Busy();
        }, (1, 7u), () => (1, 7u));

        Assert.AreEqual(3, attempts);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WriteWithRetryAsync_NewerLocalOrExternalCopy_AbandonsRetry(bool local)
    {
        var attempts = 0;
        var version = (1L, 7u);
        await ClipboardTextHelper.WriteWithRetryAsync(() =>
        {
            attempts++;
            version = local ? (2L, 7u) : (1L, 8u);
            throw Busy();
        }, version, () => version);

        Assert.AreEqual(1, attempts);
    }

    [TestMethod]
    public async Task WriteWithRetryAsync_UnrelatedFailure_PropagatesImmediately()
    {
        var attempts = 0;
        await Assert.ThrowsAsync<ExternalException>(() => ClipboardTextHelper.WriteWithRetryAsync(() =>
        {
            attempts++;
            throw new ExternalException("Other failure");
        }, (1, 7u), () => (1, 7u)));

        Assert.AreEqual(1, attempts);
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(7, 6)]
    public async Task WriteWithRetryAsync_PersistentContention_BoundedBySequenceAndRetryLimit(int sequence, int limit)
    {
        var attempts = 0;
        await Assert.ThrowsAsync<ExternalException>(() => ClipboardTextHelper.WriteWithRetryAsync(() =>
        {
            attempts++;
            throw Busy();
        }, (1, (uint)sequence), () => (1, (uint)sequence)));

        Assert.AreEqual(limit, attempts);
    }
}
