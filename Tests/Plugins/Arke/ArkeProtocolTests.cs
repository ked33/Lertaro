using System.Text.Json;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.Plugins.Arke.Tests;

[TestClass]
public sealed class ArkeProtocolTests
{
    [TestMethod]
    [DataRow("ArkeWindow", "arke", true)]
    [DataRow("arkewindow", "ARKE", true)]
    [DataRow("ArkeWindow.Popup", "arke", false)]
    [DataRow("ArkeWindow", "explorer", false)]
    [DataRow("CabinetWClass", "arke", false)]
    [DataRow("", "arke", false)]
    [DataRow("ArkeWindow", "", false)]
    public void RecognizesOnlyMainArkeWindows(string className, string processName, bool expected) =>
        Assert.AreEqual(expected, ArkeProtocol.IsArkeWindow(className, processName));

    [TestMethod]
    [DataRow("0x1A2B3C", true, 0x1A2B3CL)]
    [DataRow("0XFF", true, 0xFFL)]
    [DataRow("100", true, 0x100L)]
    [DataRow("0x0", false, 0L)]
    [DataRow("", false, 0L)]
    [DataRow("not-hex", false, 0L)]
    [DataRow(null, false, 0L)]
    public void ParsesWindowHandlesFromHexStrings(string? raw, bool expectedOk, long expectedValue)
    {
        var ok = ArkeProtocol.TryParseHwnd(raw, out var hwnd);
        Assert.AreEqual(expectedOk, ok);
        Assert.AreEqual((IntPtr)expectedValue, hwnd);
    }

    [TestMethod]
    public void ReadsActiveFolderForTheMatchingWindowOnly()
    {
        const string state = """
        {
          "v": 1,
          "windows": [
            {
              "hwnd": "0x100",
              "active": true,
              "tabs": [
                {
                  "active": false,
                  "panes": [{ "active": true, "location": { "kind": "folder", "path": "D:\\InactiveTab" } }]
                },
                {
                  "active": true,
                  "beside": true,
                  "panes": [
                    { "active": false, "location": { "kind": "folder", "path": "D:\\LeftPane" } },
                    { "active": true, "location": { "kind": "folder", "path": "D:\\RightPane\\" } }
                  ]
                }
              ]
            },
            {
              "hwnd": "0x200",
              "active": false,
              "tabs": [
                {
                  "active": true,
                  "panes": [{ "active": true, "location": { "kind": "folder", "path": "C:\\" } }]
                }
              ]
            }
          ]
        }
        """;

        Assert.AreEqual(@"D:\RightPane", ArkeProtocol.TryGetActiveFolder(state, new(0x100)));
        Assert.AreEqual(@"C:\", ArkeProtocol.TryGetActiveFolder(state, new(0x200)));
        Assert.IsNull(ArkeProtocol.TryGetActiveFolder(state, new(0x999)));
        Assert.IsNull(ArkeProtocol.TryGetActiveFolder(state, IntPtr.Zero));
    }

    [TestMethod]
    [DataRow("""{"kind":"home"}""")]
    [DataRow("""{"kind":"recycle_bin"}""")]
    [DataRow("""{"kind":"remote","url":"sftp://host/dir"}""")]
    [DataRow("""{"kind":"archive","path":"D:\\pack.zip","inside":"sub"}""")]
    [DataRow("""{"kind":"search","path":"D:\\Work","query":"foo"}""")]
    [DataRow("""{"kind":"other"}""")]
    public void NonFolderLocationsReturnNullActiveFolder(string locationJson)
    {
        var state = $$"""
        {
          "v": 1,
          "windows": [
            {
              "hwnd": "0x100",
              "active": true,
              "tabs": [
                {
                  "active": true,
                  "panes": [{ "active": true, "location": {{locationJson}} }]
                }
              ]
            }
          ]
        }
        """;

        Assert.IsNull(ArkeProtocol.TryGetActiveFolder(state, new(0x100)));
    }

    [TestMethod]
    public void ParsesOpenedFoldersInWindowAndActivePriorityOrderAndSkipsDuplicates()
    {
        const string state = """
        {
          "v": 1,
          "windows": [
            {
              "hwnd": "0x100",
              "active": true,
              "tabs": [
                {
                  "active": false,
                  "panes": [
                    { "active": true, "location": { "kind": "folder", "path": "D:\\TabOne" } },
                    { "active": false, "location": { "kind": "folder", "path": "D:\\ActiveRight" } }
                  ]
                },
                {
                  "active": true,
                  "beside": true,
                  "panes": [
                    { "active": false, "location": { "kind": "folder", "path": "D:\\ActiveLeft\\" } },
                    { "active": true, "location": { "kind": "folder", "path": "D:\\ActiveRight" } }
                  ]
                },
                {
                  "active": false,
                  "panes": [
                    { "active": true, "location": { "kind": "home" } }
                  ]
                }
              ]
            },
            {
              "hwnd": "0x200",
              "active": false,
              "tabs": [
                {
                  "active": true,
                  "panes": [
                    { "active": true, "location": { "kind": "folder", "path": "\\\\server\\share\\资料" } }
                  ]
                }
              ]
            }
          ]
        }
        """;

        OpenedFolder[] expected =
        [
            new(@"D:\ActiveRight", new(0x100)),
            new(@"D:\ActiveLeft", new(0x100)),
            new(@"D:\TabOne", new(0x100)),
            new(@"\\server\share\资料", new(0x200))
        ];

        var actual = ArkeProtocol.ParseOpenedFolders(state);
        CollectionAssert.AreEqual(expected, actual.ToArray());
    }

    [TestMethod]
    public void MalformedStateJsonReturnsNullOrEmpty()
    {
        Assert.IsNull(ArkeProtocol.TryGetActiveFolder("{not json", new(0x100)));
        Assert.IsEmpty(ArkeProtocol.ParseOpenedFolders("{not json"));
        Assert.IsEmpty(ArkeProtocol.ParseOpenedFolders(""));
    }

    [TestMethod]
    public void BuildsOpenRequestForFolderExecution()
    {
        var json = ArkeProtocol.BuildOpenRequestJson(@"D:\Work\Sub\", isDirectory: true, locate: false);
        Assert.IsNotNull(json);

        using var doc = JsonDocument.Parse(json);
        Assert.AreEqual(1, doc.RootElement.GetProperty("v").GetInt32());
        Assert.AreEqual("open", doc.RootElement.GetProperty("cmd").GetString());
        Assert.AreEqual(@"D:\Work\Sub", doc.RootElement.GetProperty("path").GetString());
        Assert.IsFalse(doc.RootElement.TryGetProperty("select", out _));
    }

    [TestMethod]
    public void PreservesDriveRootWhenOpeningDriveFolder()
    {
        var json = ArkeProtocol.BuildOpenRequestJson(@"C:\", isDirectory: true, locate: false);
        Assert.IsNotNull(json);

        using var doc = JsonDocument.Parse(json);
        Assert.AreEqual(@"C:\", doc.RootElement.GetProperty("path").GetString());
        Assert.IsFalse(doc.RootElement.TryGetProperty("select", out _));
    }

    [TestMethod]
    [DataRow(@"D:\Work\report.pdf", false, false, @"D:\Work", "report.pdf")]
    [DataRow(@"D:\Work\pack.zip", false, true, @"D:\Work", "pack.zip")]
    [DataRow(@"D:\Work\Sub\", true, true, @"D:\Work", "Sub")]
    [DataRow(@"\\server\share\docs\笔记.md", false, false, @"\\server\share\docs", "笔记.md")]
    public void BuildsParentAndSelectionRequestForFilesAndLocatedFolders(
        string targetPath,
        bool isDirectory,
        bool locate,
        string expectedParent,
        string expectedLeaf)
    {
        var json = ArkeProtocol.BuildOpenRequestJson(targetPath, isDirectory, locate);
        Assert.IsNotNull(json);

        using var doc = JsonDocument.Parse(json);
        Assert.AreEqual(1, doc.RootElement.GetProperty("v").GetInt32());
        Assert.AreEqual("open", doc.RootElement.GetProperty("cmd").GetString());
        Assert.AreEqual(expectedParent, doc.RootElement.GetProperty("path").GetString());
        var select = doc.RootElement.GetProperty("select");
        Assert.AreEqual(1, select.GetArrayLength());
        Assert.AreEqual(expectedLeaf, select[0].GetString());
    }

    [TestMethod]
    [DataRow(@"C:\", true, true)]
    [DataRow("relative\\path", true, false)]
    [DataRow("", false, false)]
    public void RejectsUnlocatableOrRelativeTargets(string targetPath, bool isDirectory, bool locate) =>
        Assert.IsNull(ArkeProtocol.BuildOpenRequestJson(targetPath, isDirectory, locate));

    [TestMethod]
    [DataRow("""{"v":1,"ok":true}""", true)]
    [DataRow("""{"v":1,"error":{"code":"not_found","message":"missing"}}""", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    [DataRow("{bad", false)]
    public void ParsesOkResponse(string? reply, bool expected) =>
        Assert.AreEqual(expected, ArkeProtocol.IsOkResponse(reply));
}
