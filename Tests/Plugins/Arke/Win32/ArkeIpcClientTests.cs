using Lertaro.Plugins.Arke.Win32;

namespace Lertaro.Plugins.Arke.Tests.Win32;

[TestClass]
public sealed class ArkeIpcClientTests
{
    [TestMethod]
    [DataRow(null, false, false, 1460, true)]
    [DataRow(null, true, true, 0, true)]
    [DataRow(null, true, false, 0, false)]
    [DataRow(null, false, false, 5, false)]
    [DataRow("""{"ok":true}""", true, true, 0, false)]
    [DataRow("""{"error":{"code":"not_found"}}""", true, true, 0, false)]
    public void OnlyUnconfirmedDeliveryDefersToTheOriginalRequest(string? reply, bool sent, bool handled, int error, bool pending) =>
        Assert.AreEqual(pending, ArkeIpcClient.IsReplyPending(reply, sent, handled, error));
}
