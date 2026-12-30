using System.Diagnostics;
using System.Text.Json;

namespace Lertaro.Plugins.Arke.Tests;

[TestClass]
public sealed class ArkeFolderLocatorTests
{
    private const string Exe = @"C:\Program Files\Arke\arke.exe";

    [TestMethod]
    [DataRow("")]
    [DataRow("{8f3b6c21-4e7a-4d2b-9c5e-a1d04f7e3340}")]
    public void RecognizesBothArkeFolderVerbModes(string handler) =>
        Assert.AreEqual(Exe, ArkeFolderLocator.ParseRegistration($"\"{Exe}\" \"%1\"", handler));

    [TestMethod]
    [DataRow(null, "")]
    [DataRow("\"C:\\Tools\\arke.exe\" \"%1\"", "{other}")]
    [DataRow("\"C:\\Tools\\arke.exe\" --new-window \"%1\"", "")]
    [DataRow("\"C:\\Tools\\other.exe\" \"%1\"", "")]
    [DataRow("\"arke.exe\" \"%1\"", "")]
    [DataRow("\"C:\\other.exe\" \"C:\\Tools\\arke.exe\" \"%1\"", "")]
    public void IgnoresUnrelatedOrMalformedRegistrations(string? command, string? handler) =>
        Assert.IsNull(ArkeFolderLocator.ParseRegistration(command, handler));

    [TestMethod]
    [DataRow(@"C:\Links\file.lnk", @"C:\Links", "file.lnk")]
    [DataRow(@"C:\Program Files\Example\tool.exe", @"C:\Program Files\Example", "tool.exe")]
    [DataRow(@"D:\资料\目标 1,2\", @"D:\资料", "目标 1,2")]
    [DataRow(@"\\server\share\folder\report.zip", @"\\server\share\folder", "report.zip")]
    public void BothTransportsSelectTheLeafInItsParent(string item, string parent, string name)
    {
        var hwnd = new IntPtr(42);
        string? request = null;
        ProcessStartInfo? startInfo = null;
        Assert.IsTrue(ArkeFolderLocator.Dispatch(item, Exe, hwnd, (target, json) =>
        {
            request = json;
            return target == hwnd;
        }, _ => throw new InvalidOperationException("An open window must not launch the CLI.")));

        Assert.IsNotNull(request);
        using var doc = JsonDocument.Parse(request);
        var root = doc.RootElement;
        Assert.AreEqual(1, root.GetProperty("v").GetInt32());
        Assert.AreEqual("open", root.GetProperty("cmd").GetString());
        Assert.AreEqual(parent, root.GetProperty("path").GetString());
        Assert.IsTrue(root.GetProperty("new_tab").GetBoolean());
        Assert.AreEqual(1, root.GetProperty("select").GetArrayLength());
        Assert.AreEqual(name, root.GetProperty("select")[0].GetString());

        Assert.IsTrue(ArkeFolderLocator.Dispatch(item, Exe, IntPtr.Zero,
            (_, _) => throw new InvalidOperationException("There is no window."), info =>
            {
                startInfo = info;
                return true;
            }));
        Assert.IsNotNull(startInfo);
        Assert.AreEqual(Exe, startInfo.FileName);
        Assert.IsFalse(startInfo.UseShellExecute);
        Assert.HasCount(2, startInfo.ArgumentList);
        Assert.AreEqual("--api", startInfo.ArgumentList[0]);
        Assert.AreEqual(request, startInfo.ArgumentList[1]);
    }

    [TestMethod]
    public void RejectionFallsBackWithoutSendingASecondArkeRequest()
    {
        const string item = @"C:\Data\item.txt";
        Assert.IsFalse(ArkeFolderLocator.Dispatch(item, Exe, new IntPtr(42), (_, _) => false, _ => true));
        Assert.IsFalse(ArkeFolderLocator.Dispatch(item, Exe, IntPtr.Zero, (_, _) => true, _ => false));
        Assert.IsFalse(ArkeFolderLocator.Dispatch(@"C:\", Exe, IntPtr.Zero, (_, _) => true, _ => true));
    }
}
