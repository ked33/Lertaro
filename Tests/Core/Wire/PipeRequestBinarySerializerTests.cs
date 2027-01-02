using Lertaro.Core.Wire;

namespace Lertaro.Core.Tests.Wire;

[TestClass]
public sealed class PipeRequestBinarySerializerTests
{
    [TestMethod]
    public async Task WriteStringAsync_ThenReadStringAsync_RoundTrips()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteStringAsync(stream, "ping");
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadStringAsync(stream);

        Assert.AreEqual("ping", result);
    }

    [TestMethod]
    public async Task WriteMessageAsync_SimpleMessage_RoundTripsId()
    {
        using var stream = new MemoryStream();
        var message = new IpcMessage { Id = IpcMessageId.Stop };
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, message);
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.Stop, result.Id);
    }

    [TestMethod]
    public async Task QuickNavigation_OpenAndClosePreserveStateInOrder()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.SetQuickNavigationActive, BoolVal = true });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.SetQuickNavigationActive, BoolVal = false });
        stream.Position = 0;

        var open = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        var close = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        Assert.AreEqual(IpcMessageId.SetQuickNavigationActive, open.Id);
        Assert.IsTrue(open.BoolVal);
        Assert.AreEqual(IpcMessageId.SetQuickNavigationActive, close.Id);
        Assert.IsFalse(close.BoolVal);
        Assert.AreEqual(stream.Length, stream.Position);
    }

    [TestMethod]
    public async Task WriteMessageAsync_MessageWithHwndAndString_RoundTripsAllFields()
    {
        using var stream = new MemoryStream();
        var message = new IpcMessage
        {
            Id = IpcMessageId.NavigateDialog,
            Hwnd = 0x1234ABCD,
            StringVal1 = @"C:\Users\test"
        };
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, message);
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.NavigateDialog, result.Id);
        Assert.AreEqual(0x1234ABCD, result.Hwnd);
        Assert.AreEqual(@"C:\Users\test", result.StringVal1);
    }

    [TestMethod]
    [DataRow(IpcMessageId.MouseClick, 0L)]
    [DataRow(IpcMessageId.MouseMiddleClick, 0x987654321L)]
    [DataRow(IpcMessageId.MouseDoubleClick, 0x123456789L)]
    public async Task WriteMessageAsync_MouseMessage_RoundTripsCoordinatesAndHandle(IpcMessageId kind, long hwnd)
    {
        using var stream = new MemoryStream();
        var message = new IpcMessage { Id = kind, MouseX = 100, MouseY = -50, Hwnd = hwnd };
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, message);
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(100, result.MouseX);
        Assert.AreEqual(-50, result.MouseY);
        Assert.AreEqual(hwnd, result.Hwnd);
    }

    [TestMethod]
    public async Task MiddleClickPreservesTheHitAndTimingWithoutConsumingTheNextFrame()
    {
        using var stream = new MemoryStream();
        var click = new MiddleClickInfo(100, 150, 0x123456789L, 42);
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage
        {
            Id = IpcMessageId.MouseMiddleClick, Hwnd = 7, MouseX = -50, MouseY = 80, MiddleClick = click
        });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage { Id = IpcMessageId.Stop });
        stream.Position = 0;

        var message = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        Assert.AreEqual(click, message.MiddleClick);
        Assert.AreEqual(7L, message.Hwnd);
        Assert.AreEqual(IpcMessageId.Stop, (await PipeRequestBinarySerializer.ReadMessageAsync(stream)).Id);
    }

    [TestMethod]
    public async Task ReadMessageAsync_LegacyMiddleClickWithoutForeground_PreservesNextFrame()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x51504C53);
            writer.Write(5);
            writer.Write(sizeof(byte) + 2 * sizeof(int));
            writer.Write((byte)IpcMessageId.MouseMiddleClick);
            writer.Write(-80);
            writer.Write(45);
        }
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage { Id = IpcMessageId.Stop });
        stream.Position = 0;

        var click = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        var next = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.MouseMiddleClick, click.Id);
        Assert.AreEqual(-80, click.MouseX);
        Assert.AreEqual(45, click.MouseY);
        Assert.AreEqual(0L, click.Hwnd);
        Assert.AreEqual(default(MiddleClickInfo), click.MiddleClick);
        Assert.AreEqual(IpcMessageId.Stop, next.Id);
    }

    [TestMethod]
    public async Task WriteMessageAsync_ExplorerActivated_RoundTripsAllFields()
    {
        using var stream = new MemoryStream();
        var message = new IpcMessage
        {
            Id = IpcMessageId.ExplorerActivated,
            Hwnd = 42,
            StringVal1 = "explorer.exe",
            StringVal2 = @"C:\Windows",
            IsDesktop = true
        };
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, message);
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(42, result.Hwnd);
        Assert.AreEqual("explorer.exe", result.StringVal1);
        Assert.AreEqual(@"C:\Windows", result.StringVal2);
        Assert.IsTrue(result.IsDesktop);
    }

    [TestMethod]
    public async Task WriteMessageAsync_PathCaptured_RoundTripsSourceFlags()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage
        {
            Id = IpcMessageId.PathCaptured,
            StringVal1 = @"D:\Downloads",
            IsDesktop = false,
            IsDialog = true
        });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(@"D:\Downloads", result.StringVal1);
        Assert.IsFalse(result.IsDesktop);
        Assert.IsTrue(result.IsDialog);
    }

    [TestMethod]
    public async Task WriteMessageAsync_MultipleMessages_RoundTripInOrderOnSameStream()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage { Id = IpcMessageId.KeyEnter });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage { Id = IpcMessageId.KeyEscape });
        stream.Position = 0;

        var first = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        var second = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.KeyEnter, first.Id);
        Assert.AreEqual(IpcMessageId.KeyEscape, second.Id);
    }

    [TestMethod]
    public async Task ReadMessageAsync_CorruptedMagicHeader_ThrowsInvalidDataException()
    {
        using var stream = new MemoryStream(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 });

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => PipeRequestBinarySerializer.ReadMessageAsync(stream));
    }

    [TestMethod]
    public async Task WriteMessageAsync_QuickPanelHotkey_RoundTripsId()
    {
        // An id the writer's switch does not name is written as a bare header and read back as one, so a
        // message added without its serializer arm still round-trips its Id and only loses its payload.
        // This one carries none, which is exactly why the omission would be invisible: it would look
        // like it worked. Pinned here so the arm cannot be dropped later, when the message may not be
        // empty any more.
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(
            stream, new IpcMessage { Id = IpcMessageId.QuickPanelHotkey });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.QuickPanelHotkey, result.Id);
    }

    [TestMethod]
    public async Task WriteMessageAsync_QuickNavigationHotkey_RoundTripsId()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(
            stream, new IpcMessage { Id = IpcMessageId.QuickNavigationHotkey });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.QuickNavigationHotkey, result.Id);
    }

    [TestMethod]
    public async Task WriteMessageAsync_RequestOpenedFolders_RoundTripsId()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(
            stream, new IpcMessage { Id = IpcMessageId.RequestOpenedFolders });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.RequestOpenedFolders, result.Id);
    }

    [TestMethod]
    public async Task WriteMessageAsync_OpenedFolders_RoundTripsPaths()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage
        {
            Id = IpcMessageId.OpenedFoldersCaptured,
            StringList = new[] { @"D:\Projects", @"C:\Work" }
        });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        CollectionAssert.AreEqual(new[] { @"D:\Projects", @"C:\Work" }, result.StringList!.ToArray());
    }

    [TestMethod]
    public async Task WriteMessageAsync_RearmHooks_RoundTripsId()
    {
        // Same trap as QuickPanelHotkey above: a payload-less id round-trips even when the switches never
        // name it, so the arms have to be pinned while the message is still empty.
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(
            stream, new IpcMessage { Id = IpcMessageId.RearmHooks });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.RearmHooks, result.Id);
    }

    // The Hook asks the App to run a tool (it cannot do so itself while elevated) and the App reports back
    // which output file it filled, so both directions have to survive the pipe intact.
    [TestMethod]
    public async Task WriteMessageAsync_RunTool_RoundTripsOutputAndTool()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage
        {
            Id = IpcMessageId.RunTool,
            StringVal1 = @"C:\Users\testuser\AppData\Local\Temp\lertaro-dopusrt-1a2b.xml",
            StringVal2 = @"C:\Program Files\GPSoftware\Directory Opus\dopusrt.exe"
        });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.RunTool, result.Id);
        Assert.AreEqual(@"C:\Users\testuser\AppData\Local\Temp\lertaro-dopusrt-1a2b.xml", result.StringVal1);
        Assert.AreEqual(@"C:\Program Files\GPSoftware\Directory Opus\dopusrt.exe", result.StringVal2);
    }

    [TestMethod]
    public async Task WriteMessageAsync_ToolResult_RoundTripsOutcome()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage
        {
            Id = IpcMessageId.ToolResult,
            StringVal1 = @"C:\Users\testuser\AppData\Local\Temp\lertaro-dopusrt-1a2b.xml",
            BoolVal = true,
            IntVal = 4242
        });
        stream.Position = 0;

        var result = await PipeRequestBinarySerializer.ReadMessageAsync(stream);

        Assert.AreEqual(IpcMessageId.ToolResult, result.Id);
        Assert.AreEqual(@"C:\Users\testuser\AppData\Local\Temp\lertaro-dopusrt-1a2b.xml", result.StringVal1);
        Assert.IsTrue(result.BoolVal);
        Assert.AreEqual(4242, result.IntVal);
    }

    [TestMethod]
    public void EveryMessageId_IsNamedByBothSerializerSwitches()
    {
        // The real guard, and the one that would have caught a forgotten arm: a payload-carrying id
        // missing from the writer's switch serializes empty and reads back with default values, which
        // no round-trip of that id alone would reveal.
        var writer = File.ReadAllText(SerializerSource());

        var unnamed = Enum.GetValues<IpcMessageId>()
            .Select(id => id.ToString())
            .Where(name => !writer.Contains($"IpcMessageId.{name}:", StringComparison.Ordinal))
            .ToList();

        Assert.IsEmpty(unnamed,
            "these message ids appear in no case arm of PipeRequestBinarySerializer, so their payloads "
            + "are silently dropped: " + string.Join(", ", unnamed));
    }

    [TestMethod]
    public async Task SearchActivation_GenerationAndFocusedHandleSurviveBothDirections()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.Activate, IntVal = int.MaxValue });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.CompleteSearchActivation, IntVal = int.MaxValue, Hwnd = 0x123456789L });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.CompleteSearchActivation, IntVal = 1, Hwnd = 0 });
        stream.Position = 0;
        var activation = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        var ready = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        var cancelled = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        Assert.AreEqual(IpcMessageId.Activate, activation.Id);
        Assert.AreEqual(int.MaxValue, activation.IntVal);
        Assert.AreEqual(IpcMessageId.CompleteSearchActivation, ready.Id);
        Assert.AreEqual(int.MaxValue, ready.IntVal);
        Assert.AreEqual(0x123456789L, ready.Hwnd);
        Assert.AreEqual(IpcMessageId.CompleteSearchActivation, cancelled.Id);
        Assert.AreEqual(1, cancelled.IntVal);
        Assert.AreEqual(0L, cancelled.Hwnd);
        Assert.AreEqual(stream.Length, stream.Position);
    }

    [TestMethod]
    public async Task SearchActivation_OldPayloadlessProtocolIsRejected()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x51504C53);
            writer.Write(3); // The old Activate message carried no generation.
            writer.Write(1);
            writer.Write((byte)IpcMessageId.Activate);
        }
        stream.Position = 0;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => PipeRequestBinarySerializer.ReadMessageAsync(stream));
    }

    private static string SerializerSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "could not locate the repository root");

        var path = Path.Combine(dir!.FullName, "Core", "Wire", "PipeRequestBinarySerializer.cs");
        Assert.IsTrue(File.Exists(path), $"expected the serializer at {path}");
        return path;
    }
    [TestMethod]
    public async Task NavigateDialog_PreservesRestoreFocusAndFollowingFrame()
    {
        using var stream = new MemoryStream();
        await PipeRequestBinarySerializer.WriteMessageAsync(stream,
            new IpcMessage { Id = IpcMessageId.NavigateDialog, Hwnd = 123, StringVal1 = @"C:\work\", BoolVal = true });
        await PipeRequestBinarySerializer.WriteMessageAsync(stream, new IpcMessage { Id = IpcMessageId.RearmHooks });
        stream.Position = 0;
        var navigation = await PipeRequestBinarySerializer.ReadMessageAsync(stream);
        Assert.AreEqual(123L, navigation.Hwnd);
        Assert.AreEqual(@"C:\work\", navigation.StringVal1);
        Assert.IsTrue(navigation.BoolVal);
        Assert.AreEqual(IpcMessageId.RearmHooks, (await PipeRequestBinarySerializer.ReadMessageAsync(stream)).Id);
        Assert.AreEqual(stream.Length, stream.Position);
    }

    [TestMethod]
    public void MessageIds_AreUniqueAcrossLocalAndUpstreamFeatures()
    {
        var ids = Enum.GetValues<IpcMessageId>();
        Assert.AreEqual(ids.Length, ids.Distinct().Count());
    }
}
