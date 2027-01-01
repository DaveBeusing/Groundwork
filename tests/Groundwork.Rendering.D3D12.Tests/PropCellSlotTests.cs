using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropCellSlotTests
{
    [TestMethod]
    public void EveryCellKeepsOneStagedSlotWhileCellsLeaveAndReturn()
    {
        const int capacity = 12;
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var stream = new D3D12PropCells(new(capacity, capacity, capacity, capacity, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var cells = Enumerable.Range(0, capacity).Select(index => new PropCellKey(index, 0, 0)).ToArray();
        stream.Publish(new(Guid.NewGuid(), 1, 1, 1), cells);
        var random = new Random(7);
        var current = new Dictionary<PropCellKey, PropCellRequest>();
        var slots = new Dictionary<PropCellKey, int>();

        for (var step = 0; step < 2_000; step++)
        {
            var cell = cells[random.Next(capacity)];
            if (current.TryGetValue(cell, out var request))
            {
                // The renderer clears the staged slot itself when it has uploaded the cell.
                if (random.Next(2) == 0)
                {
                    Assert.AreEqual(PropCellResult.Accepted, stream.Admission.TryInstall(request));
                    stream.Ready[Array.FindIndex(stream.Ready, ready => ready.Request == request)] = default;
                }
                Assert.IsTrue(stream.TryEvict(cell));
                current.Remove(cell);
                slots.Remove(cell);
            }
            else
            {
                Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(cell, 1, out request));
                Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, new(0, 0, -5),
                    [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
                current.Add(cell, request);
                // A new cell takes the lowest free resident slot.
                var free = Enumerable.Range(0, capacity).First(slot => !slots.ContainsValue(slot));
                Assert.AreEqual(PropCellResult.Accepted, stream.Admission.ReadStagedLength(request, out var slot, out _));
                Assert.AreEqual(free, slot);
                slots.Add(cell, slot);
            }
            CollectionAssert.AreEquivalent(current.Values.ToArray(),
                stream.Ready.Where(ready => ready.Request.Generation != 0).Select(ready => ready.Request).ToArray());
        }
    }
}
