using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class MaterialTangentBasisTests
{
    [TestMethod]
    [DataRow(1f)]
    [DataRow(-1f)]
    public void OrthogonalizesAndPreservesNormalMapHandedness(float handedness)
    {
        Assert.IsTrue(MaterialTangentBasis.TryCreate(new(0, 0, 3), new(5, 0, 7), handedness, out var basis));
        AssertBasis(basis, handedness);
        Assert.AreEqual(Vector3.UnitZ, basis.Normal);
        Assert.AreEqual(Vector3.UnitX, basis.Tangent);
        Assert.AreEqual(handedness * Vector3.UnitY, basis.Bitangent);

        // A positive green normal-map perturbation tilts toward the declared bitangent.
        var mapped = 0.6f * basis.Bitangent + 0.8f * basis.Normal;
        Assert.AreEqual(new Vector3(0, handedness * 0.6f, 0.8f), mapped);
    }

    [TestMethod]
    public void HandlesExtremeFiniteAndSubnormalScales()
    {
        Vector3[] normals = [new(float.MaxValue, float.MaxValue, float.MaxValue),
            new(float.Epsilon, float.Epsilon, float.Epsilon),
            new(float.MaxValue, float.Epsilon, 0), new(0, 0, float.Epsilon)];
        Vector3[] tangents = [new(float.MaxValue, -float.MaxValue, float.MaxValue),
            new(float.Epsilon, -float.Epsilon, float.Epsilon),
            new(float.MaxValue, 0, float.Epsilon), new(float.MaxValue, 0, float.MaxValue)];
        for (var i = 0; i < normals.Length; i++)
        {
            Assert.IsTrue(MaterialTangentBasis.TryCreate(normals[i], tangents[i], -1, out var basis));
            AssertBasis(basis, -1);
        }
    }

    [TestMethod]
    public void RejectsDegenerateOrNonfiniteInputsAndClearsOutput()
    {
        Assert.IsFalse(default(MaterialTangentBasis).IsValid);
        Vector3[] invalid = [Vector3.Zero, new(float.NaN, 0, 1), new(0, float.PositiveInfinity, 1),
            new(0, 1, float.NegativeInfinity)];
        foreach (var vector in invalid)
        {
            Assert.IsFalse(MaterialTangentBasis.TryCreate(vector, Vector3.UnitX, 1, out var basis));
            Assert.IsFalse(basis.IsValid);
            Assert.IsFalse(MaterialTangentBasis.TryCreate(Vector3.UnitZ, vector, 1, out basis));
            Assert.IsFalse(basis.IsValid);
        }
        foreach (var factor in new[] { -5f, 1f, 7f })
        {
            Assert.IsFalse(MaterialTangentBasis.TryCreate(new(1, 2, 3), factor * new Vector3(1, 2, 3), 1, out var basis));
            Assert.IsFalse(basis.IsValid);
        }
        foreach (var handedness in new[] { 0f, 2f, float.NaN, float.PositiveInfinity, float.BitDecrement(1f) })
        {
            Assert.IsFalse(MaterialTangentBasis.TryCreate(Vector3.UnitZ, Vector3.UnitX, handedness, out var basis));
            Assert.IsFalse(basis.IsValid);
        }
    }

    private static void AssertBasis(MaterialTangentBasis basis, float handedness)
    {
        const float tolerance = 0.000001f;
        Assert.IsTrue(basis.IsValid);
        Assert.AreEqual(1f, basis.Normal.Length(), tolerance);
        Assert.AreEqual(1f, basis.Tangent.Length(), tolerance);
        Assert.AreEqual(1f, basis.Bitangent.Length(), tolerance);
        Assert.AreEqual(0f, Vector3.Dot(basis.Normal, basis.Tangent), tolerance);
        Assert.AreEqual(0f, Vector3.Dot(basis.Normal, basis.Bitangent), tolerance);
        Assert.AreEqual(0f, Vector3.Dot(basis.Tangent, basis.Bitangent), tolerance);
        Assert.IsLessThan(tolerance, Vector3.Distance(handedness * Vector3.Cross(basis.Normal, basis.Tangent), basis.Bitangent));
    }
}

