using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.Tests.Passes;

public sealed partial class RenderPlanValidatorTests
{
    private const RenderPlanCapabilities Portable = RenderPlanCapabilities.UnorderedAccess |
        RenderPlanCapabilities.ComputeDispatch | RenderPlanCapabilities.IndexedIndirect;
    private static readonly RenderComputeDispatch Dispatch = new(new(2, 1, 1), new(64, 1, 1), new(100, 1, 1));

    private static RenderResourceDescriptor Arguments(ulong slot = 1) => Buffer(slot,
        RenderResourceOrigin.Produced, RenderResourceUsage.UnorderedAccess | RenderResourceUsage.IndirectArguments);
    private static RenderPassOutput UavWrite(RenderResourceDescriptor resource) => Output(resource,
        RenderResourceState.UnorderedAccess, RenderLoadAction.Discard, coverage: RenderWriteCoverage.Complete);
    private static RenderPassDescriptor Indirect(RenderResourceDescriptor args, RenderResourceDescriptor? count = null) =>
        Pass(3, inputs: count.HasValue
            ? [Input(args, RenderResourceState.IndirectArguments), Input(count.Value, RenderResourceState.IndirectArguments)]
            : [Input(args, RenderResourceState.IndirectArguments)]) with
        { IndexedIndirect = new(args.Id, 0, 20, 2, count?.Id) };
    private static RenderResourceDescriptor ImportedArguments(ulong slot = 1, bool initialized = true) => Arguments(slot) with
    {
        Origin = RenderResourceOrigin.Imported,
        ImportedRanges = [new(Whole, RenderResourceState.IndirectArguments, initialized)]
    };
    private static ValidatedRenderPlan ValidatePortable(RenderPlanDescriptor descriptor)
    {
        Assert.IsTrue(RenderPlanValidator.TryValidate(descriptor, Portable, out var plan, out var failure), failure.ToString());
        return plan;
    }
    private static void RejectPortable(RenderPlanError error, RenderPlanDescriptor descriptor,
        RenderPlanCapabilities capabilities = Portable)
    {
        Assert.IsFalse(RenderPlanValidator.TryValidate(descriptor, capabilities, out var plan, out var failure));
        Assert.IsNull(plan);
        Assert.AreEqual(error, failure.Error, failure.ToString());
    }

    [TestMethod]
    public void PortableResetDispatchIndirectGraphRetainsInitializationAndUavOrderingObligations()
    {
        var args = Arguments();
        var count = Arguments(2);
        var reset = Pass(1, outputs: [UavWrite(args), UavWrite(count)]) with { Dispatch = Dispatch };
        var dispatch = Pass(2, [reset.Id], outputs:
            [UavWrite(args) with { Load = RenderLoadAction.Load, Coverage = RenderWriteCoverage.Partial },
             UavWrite(count) with { Load = RenderLoadAction.Load }]) with { Dispatch = Dispatch };
        var draw = Indirect(args, count) with { Dependencies = [dispatch.Id] };
        var result = ValidatePortable(new([args, count], [draw, dispatch, reset]));
        AssertOrder(result, 1, 2, 3);
        CollectionAssert.Contains(result.UavOrderingRequirements.ToArray(),
            new RenderUavOrderingRequirement(reset.Id, dispatch.Id, args.Id));
        CollectionAssert.Contains(result.UavOrderingRequirements.ToArray(),
            new RenderUavOrderingRequirement(dispatch.Id, draw.Id, count.Id));
        Assert.AreEqual(draw.IndexedIndirect, result.Passes[2].IndexedIndirect);
    }

    [TestMethod]
    public void LegacyValidationDeniesUnusedPortableUsagesImportsStatesAndDeclarations()
    {
        foreach (var usage in new[] { RenderResourceUsage.UnorderedAccess, RenderResourceUsage.IndirectArguments })
        {
            Reject(RenderPlanError.UnsupportedCapability, new([Arguments() with { Usage = usage }], []));
        }
        var legacyBuffer = Buffer(1, RenderResourceOrigin.Imported, RenderResourceUsage.CopySource,
            new RenderImportedRange(Whole, RenderResourceState.UnorderedAccess, true));
        Reject(RenderPlanError.UnsupportedCapability, new([legacyBuffer], []));
        foreach (var state in new[] { RenderResourceState.UnorderedAccess, RenderResourceState.IndirectArguments })
        {
            Reject(RenderPlanError.UnsupportedCapability, new([], [Pass(1, inputs: [new(new(1, 1), Whole, state)])]));
            Reject(RenderPlanError.UnsupportedCapability, new([], [Pass(1, outputs: [new(new(1, 1), Whole, state,
                RenderLoadAction.Discard, RenderStoreAction.Store, RenderWriteCoverage.Complete)])]));
        }
        Reject(RenderPlanError.UnsupportedCapability, new([], [Pass(1) with { Dispatch = Dispatch }]));
        Reject(RenderPlanError.UnsupportedCapability, new([], [Pass(1) with { IndexedIndirect = new(new(1, 1), 0, 20, 1) }]));
    }

    [TestMethod]
    public void PortableCapabilitiesAreIndependentAndUnknownBitsAreRejected()
    {
        RejectPortable(RenderPlanError.UnsupportedCapability, new([Arguments() with { Usage = RenderResourceUsage.UnorderedAccess }], []),
            Portable & ~RenderPlanCapabilities.UnorderedAccess);
        RejectPortable(RenderPlanError.UnsupportedCapability, new([Arguments() with { Usage = RenderResourceUsage.IndirectArguments }], []),
            Portable & ~RenderPlanCapabilities.IndexedIndirect);
        RejectPortable(RenderPlanError.UnsupportedCapability, new([], [Pass(1) with { Dispatch = Dispatch }]),
            Portable & ~RenderPlanCapabilities.ComputeDispatch);
        RejectPortable(RenderPlanError.UnsupportedCapability, new([], []), (RenderPlanCapabilities)8);
        Assert.IsTrue(RenderPlanValidator.TryValidate(new([], [Pass(1) with { Dispatch = Dispatch }]),
            RenderPlanCapabilities.ComputeDispatch, out _, out _));
    }

    [TestMethod]
    public void ImportedIndirectAndUavReadsRequireInitializedContents()
    {
        var args = ImportedArguments();
        ValidatePortable(new([args], [Indirect(args)]));
        ValidatePortable(new([args], [Pass(1, inputs: [Input(args, RenderResourceState.UnorderedAccess)])]));
        RejectPortable(RenderPlanError.UninitializedContent,
            new([ImportedArguments(initialized: false)], [Indirect(args)]));
        RejectPortable(RenderPlanError.MissingProducer, new([Arguments()], [Indirect(args)]));
        RejectPortable(RenderPlanError.UninitializedContent,
            new([ImportedArguments(initialized: false)], [Pass(1, outputs: [UavWrite(args) with { Load = RenderLoadAction.Load }])]));
    }

    [TestMethod]
    public void PortableUavHazardsRequireDependenciesAndSingleReadWriteDeclaration()
    {
        var args = Arguments();
        var write = Pass(1, outputs: [UavWrite(args)]);
        var draw = Indirect(args);
        RejectPortable(RenderPlanError.MissingDependency, new([args], [write, draw]));
        RejectPortable(RenderPlanError.MissingDependency, new([args], [write, Pass(2, outputs: [UavWrite(args)])]));
        RejectPortable(RenderPlanError.ConflictingAccess,
            new([ImportedArguments()], [write with { Inputs = [Input(args, RenderResourceState.UnorderedAccess)] }]));
        RejectPortable(RenderPlanError.InvalidOutputAction,
            new([args], [write with { Outputs = [UavWrite(args) with { Load = RenderLoadAction.Clear }] }]));
        RejectPortable(RenderPlanError.InvalidState,
            new([args], [write with { Outputs = [UavWrite(args) with { State = RenderResourceState.IndirectArguments }] }]));
        ValidatePortable(new([args], [write, draw with { Dependencies = [write.Id] }]));
    }

    [TestMethod]
    public void PartialOrDiscardedUavWritesCannotInitializeIndirectConsumption()
    {
        var args = Arguments();
        foreach (var output in new[] { UavWrite(args) with { Coverage = RenderWriteCoverage.Partial },
            UavWrite(args) with { Store = RenderStoreAction.Discard } })
        {
            var write = Pass(1, outputs: [output]);
            RejectPortable(RenderPlanError.UninitializedContent,
                new([args], [write, Indirect(args) with { Dependencies = [write.Id] }]));
        }
    }

    [TestMethod]
    public void PortableFormatsAndBufferOnlyIndirectUsageAreEnforced()
    {
        foreach (var format in Enum.GetValues<RenderResourceFormat>().Where(f => f != RenderResourceFormat.Buffer))
        {
            var texture = Color() with { Format = format, Usage = RenderResourceUsage.UnorderedAccess };
            if (format is RenderResourceFormat.Rgba8Unorm or RenderResourceFormat.Rgba16Float or RenderResourceFormat.R32Float or RenderResourceFormat.R16Float)
                ValidatePortable(new([texture], []));
            else
                RejectPortable(RenderPlanError.InvalidResource, new([texture], []));
            RejectPortable(RenderPlanError.InvalidResource,
                new([texture with { Usage = RenderResourceUsage.IndirectArguments }], []));
        }
    }

    [TestMethod]
    public void IndirectResolvesExactGenerationsInputsAndAllocationIdentities()
    {
        var args = ImportedArguments();
        var draw = Indirect(args);
        RejectPortable(RenderPlanError.StaleResourceGeneration,
            new([args], [draw with { IndexedIndirect = draw.IndexedIndirect!.Value with { Arguments = new(args.Id.Slot, 2) } }]));
        RejectPortable(RenderPlanError.UnknownResource,
            new([args], [draw with { IndexedIndirect = draw.IndexedIndirect!.Value with { Arguments = new(99, 1) } }]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments, new([args], [draw with { Inputs = [] }]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args], [draw with { Inputs = [Input(args, RenderResourceState.UnorderedAccess)] }]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args with { Usage = RenderResourceUsage.UnorderedAccess }], [draw]));
        RejectPortable(RenderPlanError.AliasedResource,
            new([args, ImportedArguments(2) with { Allocation = args.Allocation }], []));
    }

    [TestMethod]
    public void EveryIndirectInputRequiresAndMatchesBoundedConsumptionDeclaration()
    {
        var args = ImportedArguments();
        var unrelated = ImportedArguments(2);
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args], [Pass(1, inputs: [Input(args, RenderResourceState.IndirectArguments)])]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args, unrelated], [Indirect(args) with { Inputs =
                [Input(args, RenderResourceState.IndirectArguments), Input(unrelated, RenderResourceState.IndirectArguments)] }]));
        // A generic UAV producer has no compute launch claim; initialization still needs Complete coverage.
        ValidatePortable(new([Arguments()], [Pass(1, outputs: [UavWrite(Arguments())])]));
    }

    [TestMethod]
    public void IndirectArgumentEnvelopeRejectsAlignmentStorageCountAndOverflowErrors()
    {
        var args = ImportedArguments();
        var draw = Indirect(args);
        var valid = draw.IndexedIndirect!.Value;
        foreach (var invalid in new[]
        {
            valid with { ArgumentOffset = 1 }, valid with { ArgumentOffset = ulong.MaxValue - 3 },
            valid with { ArgumentOffset = 4096 }, valid with { Stride = 16 }, valid with { Stride = 21 },
            valid with { Stride = uint.MaxValue - 3 }, valid with { MaxCommandCount = 0 },
            valid with { MaxCommandCount = RenderPlanLimits.IndirectCommands + 1 },
            valid with { MaxCommandCount = uint.MaxValue }, valid with { CountOffset = 4 }
        })
            RejectPortable(RenderPlanError.InvalidIndirectArguments, new([args], [draw with { IndexedIndirect = invalid }]));
        ValidatePortable(new([args with { Extent = new(RenderExtentClass.Buffer, 40, 1) }], [draw]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args with { Extent = new(RenderExtentClass.Buffer, 39, 1) }], [draw]));
        var padded = valid with { Stride = 24 };
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args with { Extent = new(RenderExtentClass.Buffer, 44, 1) }], [draw with { IndexedIndirect = padded }]));
        ValidatePortable(new([args with { Extent = new(RenderExtentClass.Buffer, 48, 1) }], [draw with { IndexedIndirect = padded }]));
        var paddedShared = padded with { CountBuffer = args.Id, CountOffset = 44 };
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args], [draw with { IndexedIndirect = paddedShared }]));
        ValidatePortable(new([args], [draw with { IndexedIndirect = paddedShared with { CountOffset = 48 } }]));
    }

    [TestMethod]
    public void IndirectCountRequiresInitializedFourByteEnvelopeAndNoArgumentOverlap()
    {
        var args = ImportedArguments();
        var count = ImportedArguments(2);
        var draw = Indirect(args, count);
        var valid = draw.IndexedIndirect!.Value;
        ValidatePortable(new([args, count with { Extent = new(RenderExtentClass.Buffer, 4, 1) }], [draw]));
        foreach (var offset in new[] { 1UL, 4096UL, ulong.MaxValue - 3 })
            RejectPortable(RenderPlanError.InvalidIndirectArguments,
                new([args, count], [draw with { IndexedIndirect = valid with { CountOffset = offset } }]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args, count with { Extent = new(RenderExtentClass.Buffer, 3, 1) }], [draw]));
        RejectPortable(RenderPlanError.UninitializedContent,
            new([args, ImportedArguments(2, false)], [draw]));
        RejectPortable(RenderPlanError.InvalidIndirectArguments,
            new([args, count], [draw with { Inputs = [Input(args, RenderResourceState.IndirectArguments)] }]));
        var shared = Indirect(args) with { IndexedIndirect = valid with { CountBuffer = args.Id } };
        RejectPortable(RenderPlanError.InvalidIndirectArguments, new([args], [shared]));
        ValidatePortable(new([args], [shared with { IndexedIndirect = shared.IndexedIndirect!.Value with { CountOffset = 40 } }]));
    }

    [TestMethod]
    public void DispatchChecksAxesLocalProductAggregateWorkAndExactRoundedCoverage()
    {
        foreach (var invalid in new[]
        {
            Dispatch with { Groups = new(0, 1, 1) }, Dispatch with { Groups = new(65536, 1, 1) },
            Dispatch with { ThreadsPerGroup = new(0, 1, 1) }, Dispatch with { ThreadsPerGroup = new(1025, 1, 1) },
            new RenderComputeDispatch(new(1, 1, 1), new(1, 1, 65), new(1, 1, 65)),
            new RenderComputeDispatch(new(1, 1, 1), new(64, 32, 1), new(64, 32, 1)),
            Dispatch with { WorkItems = new(0, 1, 1) }, Dispatch with { WorkItems = new(129, 1, 1) },
            Dispatch with { WorkItems = new(64, 1, 1) },
            new RenderComputeDispatch(new(65535, 65535, 1), new(1, 1, 1), new(65535, 65535, 1)),
            new RenderComputeDispatch(new(uint.MaxValue, uint.MaxValue, uint.MaxValue),
                new(uint.MaxValue, uint.MaxValue, uint.MaxValue), new(uint.MaxValue, uint.MaxValue, uint.MaxValue))
        })
            RejectPortable(RenderPlanError.InvalidDispatch, new([], [Pass(1) with { Dispatch = invalid }]));
        ValidatePortable(new([], [Pass(1) with { Dispatch = Dispatch }]));
        ValidatePortable(new([], [Pass(1) with { Dispatch = new(new(1024, 1024, 1), new(1024, 1, 1), new(1048576, 1024, 1)) }]));
        var args = ImportedArguments();
        RejectPortable(RenderPlanError.InvalidDispatch,
            new([args], [Indirect(args) with { Dispatch = Dispatch }]));
    }
}
