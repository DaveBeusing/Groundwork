using System.Collections.Immutable;

namespace Groundwork.Rendering.Passes;

public static partial class RenderPlanValidator
{
    private static RenderPlanFailure CheckPortableDeclarations(
        ReadOnlySpan<RenderResourceDescriptor> resources, ReadOnlySpan<RenderPassDescriptor> passes,
        RenderPlanCapabilities capabilities)
    {
        const RenderPlanCapabilities all = RenderPlanCapabilities.UnorderedAccess |
            RenderPlanCapabilities.ComputeDispatch | RenderPlanCapabilities.IndexedIndirect;
        if ((capabilities & ~all) != 0)
        {
            return new(RenderPlanError.UnsupportedCapability);
        }

        foreach (var resource in resources)
        {
            if (((resource.Usage & RenderResourceUsage.UnorderedAccess) != 0 &&
                 !capabilities.HasFlag(RenderPlanCapabilities.UnorderedAccess)) ||
                ((resource.Usage & RenderResourceUsage.IndirectArguments) != 0 &&
                 !capabilities.HasFlag(RenderPlanCapabilities.IndexedIndirect)))
            {
                return new(RenderPlanError.UnsupportedCapability, Resource: resource.Id);
            }

            foreach (var imported in resource.ImportedRanges.AsSpan())
            {
                if (!PermitsState(imported.State, capabilities))
                {
                    return new(RenderPlanError.UnsupportedCapability, Resource: resource.Id);
                }
            }
        }

        foreach (var pass in passes)
        {
            foreach (var input in pass.Inputs.AsSpan())
            {
                if (!PermitsState(input.State, capabilities))
                {
                    return new(RenderPlanError.UnsupportedCapability, pass.Id, input.Resource);
                }
            }
            foreach (var output in pass.Outputs.AsSpan())
            {
                if (!PermitsState(output.State, capabilities))
                {
                    return new(RenderPlanError.UnsupportedCapability, pass.Id, output.Resource);
                }
            }
            if (pass.Dispatch is { } dispatch)
            {
                if (!capabilities.HasFlag(RenderPlanCapabilities.ComputeDispatch))
                {
                    return new(RenderPlanError.UnsupportedCapability, pass.Id);
                }
                if (pass.IndexedIndirect.HasValue || !ValidDispatch(dispatch))
                {
                    return new(RenderPlanError.InvalidDispatch, pass.Id);
                }
            }
            if (pass.IndexedIndirect is { } indirect)
            {
                if (!capabilities.HasFlag(RenderPlanCapabilities.IndexedIndirect))
                {
                    return new(RenderPlanError.UnsupportedCapability, pass.Id);
                }
                var failure = CheckIndirect(resources, pass, indirect);
                if (failure.Error != RenderPlanError.None)
                {
                    return failure;
                }
            }
            // Every indirect consumption must carry its bounded byte/command envelope.
            foreach (var input in pass.Inputs.AsSpan())
            {
                if (input.State == RenderResourceState.IndirectArguments &&
                    (pass.IndexedIndirect is not { } declaration ||
                     (input.Resource != declaration.Arguments && input.Resource != declaration.CountBuffer)))
                {
                    return new(RenderPlanError.InvalidIndirectArguments, pass.Id, input.Resource);
                }
            }
        }
        return default;
    }

    private static bool PermitsState(RenderResourceState state, RenderPlanCapabilities capabilities) => state switch
    {
        RenderResourceState.UnorderedAccess => capabilities.HasFlag(RenderPlanCapabilities.UnorderedAccess),
        RenderResourceState.IndirectArguments => capabilities.HasFlag(RenderPlanCapabilities.IndexedIndirect),
        _ => true
    };

    private static bool ValidDispatch(RenderComputeDispatch dispatch)
    {
        var groups = dispatch.Groups;
        var local = dispatch.ThreadsPerGroup;
        var work = dispatch.WorkItems;
        if (!ValidDispatchAxis(groups.X, local.X, work.X, RenderPlanLimits.ThreadsPerGroupAxis) ||
            !ValidDispatchAxis(groups.Y, local.Y, work.Y, RenderPlanLimits.ThreadsPerGroupAxis) ||
            !ValidDispatchAxis(groups.Z, local.Z, work.Z, RenderPlanLimits.ThreadsPerGroupZ))
        {
            return false;
        }
        var localProduct = (ulong)local.X * local.Y * local.Z;
        // Axis bounds make both products fit ulong before the aggregate admission check.
        return localProduct <= RenderPlanLimits.ThreadsPerGroup &&
            (ulong)groups.X * groups.Y * groups.Z * localProduct <= RenderPlanLimits.DispatchThreads;
    }

    private static bool ValidDispatchAxis(uint groups, uint local, uint work, uint localLimit) =>
        groups is > 0 and <= RenderPlanLimits.DispatchGroupsPerAxis && local > 0 && local <= localLimit &&
        work > 0 && groups == ((ulong)work + local - 1) / local;

    private static RenderPlanFailure CheckIndirect(ReadOnlySpan<RenderResourceDescriptor> resources,
        RenderPassDescriptor pass, RenderIndexedIndirectDraw indirect)
    {
        var failure = ResolveIndirectInput(resources, pass, indirect.Arguments, out var arguments);
        if (failure.Error != RenderPlanError.None)
        {
            return failure;
        }
        if (indirect.MaxCommandCount is 0 or > RenderPlanLimits.IndirectCommands || indirect.Stride < 20 ||
            indirect.Stride % 4 != 0 || indirect.ArgumentOffset % 4 != 0)
        {
            return new(RenderPlanError.InvalidIndirectArguments, pass.Id, indirect.Arguments);
        }
        // Reserve every full command stride, including final padding; subtraction avoids offset overflow.
        var bytes = (ulong)indirect.MaxCommandCount * indirect.Stride;
        if (!FitsBuffer(arguments, indirect.ArgumentOffset, bytes))
        {
            return new(RenderPlanError.InvalidIndirectArguments, pass.Id, indirect.Arguments);
        }
        if (indirect.CountBuffer is { } countId)
        {
            failure = ResolveIndirectInput(resources, pass, countId, out var count);
            if (failure.Error != RenderPlanError.None)
            {
                return failure;
            }
            if (indirect.CountOffset % 4 != 0 || !FitsBuffer(count, indirect.CountOffset, 4) ||
                (countId == indirect.Arguments && indirect.CountOffset < indirect.ArgumentOffset + bytes &&
                 indirect.ArgumentOffset < indirect.CountOffset + 4))
            {
                return new(RenderPlanError.InvalidIndirectArguments, pass.Id, countId);
            }
        }
        else if (indirect.CountOffset != 0)
        {
            return new(RenderPlanError.InvalidIndirectArguments, pass.Id, indirect.Arguments);
        }
        return default;
    }

    private static bool FitsBuffer(RenderResourceDescriptor resource, ulong offset, ulong bytes) =>
        resource.Format == RenderResourceFormat.Buffer && resource.Extent.Class == RenderExtentClass.Buffer &&
        resource.Extent.Width > 0 && offset <= (ulong)resource.Extent.Width &&
        bytes <= (ulong)resource.Extent.Width - offset;

    private static RenderPlanFailure ResolveIndirectInput(ReadOnlySpan<RenderResourceDescriptor> resources,
        RenderPassDescriptor pass, RenderResourceId id, out RenderResourceDescriptor resource)
    {
        resource = default;
        var failure = ResolveAccess(resources, pass.Id, id, new(0, 1), out var index);
        if (failure.Error != RenderPlanError.None)
        {
            return failure;
        }
        resource = resources[index];
        if (!SupportsState(resource, RenderResourceState.IndirectArguments) || resource.Format != RenderResourceFormat.Buffer)
        {
            return new(RenderPlanError.InvalidIndirectArguments, pass.Id, id);
        }
        foreach (var input in pass.Inputs.AsSpan())
        {
            if (input.Resource == id && input.State == RenderResourceState.IndirectArguments && input.Range == new RenderSubresourceRange(0, 1))
            {
                return default;
            }
        }
        return new(RenderPlanError.InvalidIndirectArguments, pass.Id, id);
    }

    private static ImmutableArray<RenderUavOrderingRequirement> CollectUavOrdering(
        ReadOnlySpan<RenderResourceDescriptor> resources, ReadOnlySpan<RenderPassDescriptor> passes,
        ReadOnlySpan<PlannedAccess> accesses)
    {
        var hasUav = false;
        foreach (var access in accesses)
        {
            hasUav |= access.State == RenderResourceState.UnorderedAccess;
        }
        if (!hasUav)
        {
            return [];
        }
        // Each entry comes from a distinct pair among at most RenderPlanLimits.Accesses accesses.
        var result = ImmutableArray.CreateBuilder<RenderUavOrderingRequirement>();
        var seen = new HashSet<RenderUavOrderingRequirement>();
        for (var i = 0; i < accesses.Length; i++)
        {
            var access = accesses[i];
            foreach (var previous in accesses[..i])
            {
                if (previous.Resource == access.Resource && Overlaps(previous.Range, access.Range) &&
                    (previous.Writes || access.Writes) &&
                    (previous.State == RenderResourceState.UnorderedAccess || access.State == RenderResourceState.UnorderedAccess))
                {
                    var requirement = new RenderUavOrderingRequirement(passes[previous.Pass].Id,
                        passes[access.Pass].Id, resources[access.Resource].Id);
                    if (seen.Add(requirement))
                    {
                        result.Add(requirement);
                    }
                }
            }
        }
        return result.ToImmutable();
    }
}
