namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class RenderIceDirectionTests
{
    private static readonly PropPoint Pole = new(0, 1, 0);

    [TestMethod]
    public void InvalidLatitudeCannotBecomeADirection()
    {
        foreach (var sine in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity,
            Math.BitDecrement(-1d), Math.BitIncrement(1d), -2d, 2d })
        {
            var error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RenderIce.Direction(Pole, 0, sine));
            Assert.AreEqual("sine", error.ParamName);
        }
    }

    [TestMethod]
    public void AcceptedLatitudesStayOnTheUnitSphere()
    {
        foreach (var sine in new[] { -1d, -.7, 0, .7, 1 })
        for (var longitude = 0; longitude < RenderIce.Longitudes; longitude++)
        {
            var direction = RenderIce.Direction(Pole, longitude, sine);
            Assert.IsTrue(double.IsFinite(direction.X) && double.IsFinite(direction.Y) && double.IsFinite(direction.Z));
            Assert.AreEqual(1d, direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z, 1e-12);
            Assert.AreEqual(sine, direction.Y, 1e-12);
        }
    }

    [TestMethod]
    public void LongitudesWrapAndThePolesDoNotDependOnLongitude()
    {
        var first = RenderIce.Direction(Pole, 0, .7);
        var wrapped = RenderIce.Direction(Pole, RenderIce.Longitudes, .7);
        Assert.AreEqual(first.X, wrapped.X, 1e-12);
        Assert.AreEqual(first.Y, wrapped.Y, 1e-12);
        Assert.AreEqual(first.Z, wrapped.Z, 1e-12);
        foreach (var longitude in new[] { int.MinValue, -1, 0, 1, int.MaxValue })
        {
            Assert.AreEqual(Pole, RenderIce.Direction(Pole, longitude, 1));
            Assert.AreEqual(new PropPoint(0, -1, 0), RenderIce.Direction(Pole, longitude, -1));
        }
    }
}
