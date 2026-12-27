using DeskFerry.Core;
using Xunit;

namespace DeskFerry.Core.Tests;

public class ProductInfoTests
{
    [Fact]
    public void Title_is_name_then_three_part_version()
    {
        Assert.Matches(@"^DeskFerry \d+\.\d+\.\d+$", ProductInfo.Title);
    }

    [Fact]
    public void Protocol_version_is_1()
    {
        Assert.Equal(1, ProductInfo.ProtocolVersion);
    }
}
