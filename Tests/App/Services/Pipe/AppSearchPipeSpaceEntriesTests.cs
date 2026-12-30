using System.IO;
using Lertaro.App.Services.Pipe;
using Lertaro.Core.Services.Search;
using Lertaro.Core.Wire;

namespace Lertaro.App.Tests.Services.Pipe;

[TestClass]
public sealed class AppSearchPipeSpaceEntriesTests
{
    [TestMethod]
    public async Task WriteAsync_DisabledRejectsTheRequestBeforeQueryingIndexes()
    {
        using var pipe = new MemoryStream();
        using var search = new SearchService();

        await AppSearchPipeSpaceEntries.WriteAsync(search, @"C:\", pipe, enabled: false);
        pipe.Position = 0;
        var response = await PipeResponseBinarySerializer.ReadAsync(pipe);

        Assert.AreEqual(PipeResponseKind.Error, response.Kind);
        StringAssert.Contains(response.Message, "disabled");
        Assert.IsNull(response.SpaceEntries);
    }
}
