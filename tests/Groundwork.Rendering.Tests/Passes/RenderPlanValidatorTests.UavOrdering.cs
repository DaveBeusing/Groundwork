using System.Collections.Immutable;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.Tests.Passes;

public sealed partial class RenderPlanValidatorTests
{
    [TestMethod]
    public void UavOrderingReportsTheExactHazardsAcrossStateChanges()
    {
        var args = Arguments() with { Usage = Arguments().Usage | RenderResourceUsage.CopyDestination };
        var write = Pass(50, outputs: [UavWrite(args)]);
        var read = Pass(10, [write.Id], [Input(args, RenderResourceState.UnorderedAccess)]);
        var overwrite = Pass(30, [read.Id], outputs:
            [Output(args, RenderResourceState.CopyDestination, RenderLoadAction.Discard,
                coverage: RenderWriteCoverage.Complete)]);
        var draw = Indirect(args) with { Id = new(20), Dependencies = [overwrite.Id] };

        var plan = ValidatePortable(new([args], [draw, overwrite, write, read]));
        CollectionAssert.AreEqual(new RenderUavOrderingRequirement[]
        {
            new(write.Id, read.Id, args.Id),
            new(write.Id, overwrite.Id, args.Id),
            new(read.Id, overwrite.Id, args.Id),
            new(write.Id, draw.Id, args.Id)
        }, plan.UavOrderingRequirements.ToArray());
        // The UAV read -> copy write requires ordering despite there being no UAV write in that pair.
        // Copy write -> indirect read still requires its dependency/state transition, but is not a UAV pair.
    }

    [TestMethod]
    public void UavReadsDoNotInventWriteHazardsOrRemoveStateDependencies()
    {
        var resource = Buffer(1, RenderResourceOrigin.Imported,
            RenderResourceUsage.UnorderedAccess | RenderResourceUsage.ShaderRead,
            new RenderImportedRange(Whole, RenderResourceState.UnorderedAccess, true));
        var read = Pass(1, inputs: [Input(resource, RenderResourceState.UnorderedAccess)]);
        var anotherRead = Pass(2, inputs: [Input(resource, RenderResourceState.UnorderedAccess)]);
        Assert.IsTrue(ValidatePortable(new([resource], [anotherRead, read]))
            .UavOrderingRequirements.IsEmpty);

        var shaderRead = Pass(3, inputs: [Input(resource)]);
        RejectPortable(RenderPlanError.MissingDependency, new([resource], [read, shaderRead]));
        Assert.IsTrue(ValidatePortable(new([resource],
            [shaderRead with { Dependencies = [read.Id] }, read])).UavOrderingRequirements.IsEmpty);
    }

    [TestMethod]
    public void DisjointUavMipWritesDoNotRequireOrdering()
    {
        var texture = Color() with { MipLevels = 2, Usage = RenderResourceUsage.UnorderedAccess };
        var firstMip = Pass(1, outputs: [UavWrite(texture) with { Range = new(0, 1) }]);
        var secondMip = Pass(2, outputs: [UavWrite(texture) with { Range = new(1, 1) }]);
        Assert.IsTrue(ValidatePortable(new([texture], [secondMip, firstMip]))
            .UavOrderingRequirements.IsEmpty);
    }

    [TestMethod]
    public void OverlappingMipAccessesDeduplicateByPassPairAndResource()
    {
        var texture = Color() with { MipLevels = 3, Usage = RenderResourceUsage.UnorderedAccess };
        var writer = Pass(1, outputs:
        [
            UavWrite(texture) with { Range = new(0, 1) },
            UavWrite(texture) with { Range = new(1, 1) }
        ]);
        var reader = Pass(2, [writer.Id], [new(texture.Id, new(0, 2), RenderResourceState.UnorderedAccess)]);
        var plan = ValidatePortable(new([texture], [reader, writer]));
        CollectionAssert.AreEqual(new RenderUavOrderingRequirement[]
        {
            new(writer.Id, reader.Id, texture.Id)
        }, plan.UavOrderingRequirements.ToArray());
    }

    [TestMethod]
    public void UavReadBeforeOverwriteRequiresDependencyAndRejectsWithoutPlan()
    {
        var resource = Buffer(1, RenderResourceOrigin.Imported,
            RenderResourceUsage.UnorderedAccess | RenderResourceUsage.CopyDestination,
            new RenderImportedRange(Whole, RenderResourceState.UnorderedAccess, true));
        var reader = Pass(1, inputs: [Input(resource, RenderResourceState.UnorderedAccess)]);
        var writer = Pass(2, outputs:
            [Output(resource, RenderResourceState.CopyDestination, RenderLoadAction.Discard,
                coverage: RenderWriteCoverage.Complete)]);

        RejectPortable(RenderPlanError.MissingDependency, new([resource], [writer, reader]));
        var plan = ValidatePortable(new([resource], [writer with { Dependencies = [reader.Id] }, reader]));
        CollectionAssert.AreEqual(new RenderUavOrderingRequirement[]
        {
            new(reader.Id, writer.Id, resource.Id)
        }, plan.UavOrderingRequirements.ToArray());
    }

    [TestMethod]
    public void MaximumAccessGraphHasCompleteUniqueDeterministicUavRequirements()
    {
        // 64 chained passes touching eight resources fill the 512-access declaration budget.
        // Each resource has one requirement per ordered pass pair: 8 * (64 * 63 / 2) = 16,128.
        var resources = Enumerable.Range(1, 8).Select(i =>
            Buffer((ulong)i, RenderResourceOrigin.Produced, RenderResourceUsage.UnorderedAccess)).ToImmutableArray();
        var outputs = resources.Select(UavWrite).ToImmutableArray();
        var passes = Enumerable.Range(1, 64).Select(i =>
            Pass((uint)i, i == 1 ? [] : [new((uint)(i - 1))], outputs: outputs)).ToImmutableArray();
        var descriptor = new RenderPlanDescriptor(resources, passes);
        var plan = ValidatePortable(descriptor);

        Assert.HasCount(16_128, plan.UavOrderingRequirements);
        Assert.HasCount(plan.UavOrderingRequirements.Length,
            plan.UavOrderingRequirements.ToHashSet());
        var resourceIds = resources.Select(resource => resource.Id).ToHashSet();
        // These are all the valid edges in this fixture's complete ordered graph.
        // Count + uniqueness + membership therefore proves completeness, not just selected endpoints.
        Assert.IsTrue(plan.UavOrderingRequirements.All(requirement =>
            requirement.BeforePass.Value > 0 &&
            requirement.AfterPass.Value <= 64 &&
            requirement.BeforePass.Value < requirement.AfterPass.Value &&
            resourceIds.Contains(requirement.Resource)));
        Assert.IsLessThanOrEqualTo(RenderPlanLimits.UavOrderingRequirements, plan.UavOrderingRequirements.Length);
        Assert.AreEqual(new RenderUavOrderingRequirement(new(1), new(2), resources[0].Id),
            plan.UavOrderingRequirements[0]);
        Assert.AreEqual(new RenderUavOrderingRequirement(new(63), new(64), resources[^1].Id),
            plan.UavOrderingRequirements[^1]);

        var shuffled = ValidatePortable(new(resources.Reverse().ToImmutableArray(), passes.Reverse().ToImmutableArray()));
        CollectionAssert.AreEqual(plan.UavOrderingRequirements.ToArray(),
            shuffled.UavOrderingRequirements.ToArray());

        var extra = Buffer(9, RenderResourceOrigin.Produced, RenderResourceUsage.UnorderedAccess);
        RejectPortable(RenderPlanError.AccessLimit, descriptor with
        {
            Resources = resources.Add(extra),
            Passes = passes.SetItem(0, passes[0] with { Outputs = outputs.Add(UavWrite(extra)) })
        });
    }
}
