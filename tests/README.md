# Test structure

Each `Groundwork.<Module>.Tests` project retains its module namespace, references,
target platform and independent NuGet lock. Shared MSTest version, global using
and assembly non-parallelization are defined in the root `Directory.Build.props`
for projects whose names end in `.Tests`. Platform-specific assembly attributes
remain local. Changes to the common defaults follow the existing broad CI path.

Reusable fixture data and lifecycle waits live in each project's `Support/`
directory. Fixtures still construct separate state per test. Do not share
production geometric kernels with frozen/reference tests or replace distinct
clocks, counted wrappers and fault probes just because they look similar.

Use the [build guide](../docs/build-bootstrap.md) for locked Release verification
and select affected tests for iteration. Native WARP/hardware tests retain their
existing environment admission, opt-in and qualification requirements. Test names,
categories, assertions and numerical acceptance limits remain unchanged by the
fixture consolidation.
