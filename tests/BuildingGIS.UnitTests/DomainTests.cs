using BuildingGIS.Domain.Common;
using Xunit;

namespace BuildingGIS.UnitTests;

/// <summary>重点数値・境界ケース: 座標は [lon,lat] 順、lat=137 は範囲外拒否.</summary>
public class GeoPointTests
{
    [Fact]
    public void TokyoStationPoint_IsAccepted()
        => Assert.True(GeoPoint.TryCreate(139.7671, 35.6812, out _));

    [Fact]
    public void SwappedCoordinates_Rejected()
        => Assert.False(GeoPoint.TryCreate(35.0, 137.0, out _)); // lat=137 out of range

    [Theory]
    [InlineData(180.0, 90.0, true)]
    [InlineData(-180.0, -90.0, true)]
    [InlineData(180.0000001, 0.0, false)]
    [InlineData(0.0, -90.0000001, false)]
    [InlineData(double.NaN, 0.0, false)]
    [InlineData(0.0, double.PositiveInfinity, false)]
    public void BoundaryValues(double lon, double lat, bool expected)
        => Assert.Equal(expected, GeoPoint.TryCreate(lon, lat, out _));

    [Fact]
    public void InvalidPoint_Throws()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPoint(0, 91));
}

public class BboxTests
{
    [Fact]
    public void MinGreaterThanMax_Rejected()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new Bbox(140, 30, 130, 40));

    [Fact]
    public void Contains_IsBoundaryInclusive()
    {
        var box = new Bbox(139.0, 35.0, 140.0, 36.0);
        Assert.True(box.Contains(new GeoPoint(140.0, 36.0))); // exactly on boundary
        Assert.False(box.Contains(new GeoPoint(140.001, 36.0)));
    }
}

public class ResultTests
{
    [Fact]
    public void Fail_CarriesCorrelationId()
    {
        var r = Result.Fail(ErrorCode.Conflict, "msg", correlationId: "abc");
        Assert.False(r.IsSuccess);
        Assert.Equal("abc", r.Error!.CorrelationId);
        Assert.Equal(ErrorCode.Conflict, r.Error.Code);
    }
}
