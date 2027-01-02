"""Frozen workflow contracts: preserve gates, modes, filters and custody checks."""
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]
BASE = "42016a136b5030c4c901a271bfcf65e971d9baa7"


def baseline(path):
    return subprocess.check_output(
        ["git", "show", f"{BASE}:{path}"], cwd=ROOT, text=True, encoding="utf-8"
    )


def steps(text):
    chunks = re.split(r"(?=^      - name: )", text, flags=re.MULTILINE)
    return {re.match(r"      - name: ([^\n]+)", c)[1]: c for c in chunks[1:]}


def nonblank(text):
    return "\n".join(line.rstrip() for line in text.splitlines() if line.strip())


def scalar(step, key):
    match = re.search(r"^        " + re.escape(key) + r": (.+)$", step, re.MULTILINE)
    return match[1] if match else None


def environment(step):
    match = re.search(r"^        env:\n((?:          [^\n]*\n)+)", step, re.MULTILINE)
    return match[1] if match else None


def commands(step):
    # Compare complete existing test/run commands, including filters, logs and flags.
    result = []
    lines = step.splitlines()
    for i, line in enumerate(lines):
        # Shards run the same command and filter in parallel processes, so only the call name differs.
        normalized = line.strip().replace("Invoke-CiDotnetShards $shards test ", "dotnet test ", 1)
        normalized = normalized.replace("Invoke-CiDotnet ", "dotnet ", 1).replace("'--'", "--")
        if re.match(r"dotnet (test|run) ", normalized):
            following = lines[i + 1].strip() if i + 1 < len(lines) else ""
            result.append((normalized, following))
    return result


old = baseline(".github/workflows/windows-ci.yml")
new = (ROOT / ".github/workflows/windows-ci.yml").read_text(encoding="utf-8-sig")
assert old.split("    steps:", 1)[0] == new.split("    steps:", 1)[0], "Triggers/job/check/permission/default shell changed"
before, after = steps(old), steps(new)
assert before.keys() <= after.keys(), "Existing validation step removed"
assert after.keys() - before.keys() == {"Verify CI orchestration contracts"}, "Unexpected workflow-step change"
checks = 0
frame_filter_additions = {
    "Verify bounded offline spatial audio": (
        'FullyQualifiedName~WindowsAudio"',
        'FullyQualifiedName~WindowsAudio|FullyQualifiedName~InputTests|FullyQualifiedName~InputModeTests|FullyQualifiedName~KeyboardLayoutTests|FullyQualifiedName~HostLifecycleTests"',
    ),
    "Verify portable optical composition and material basis": (
        'FullyQualifiedName~CloudLightingTests|FullyQualifiedName~GroundFogFieldTests',
        'FullyQualifiedName~CloudLightingTests|FullyQualifiedName~CloudLayerFieldTests|FullyQualifiedName~CloudLightRayValidationTests|FullyQualifiedName~RenderIceDirectionTests|FullyQualifiedName~Groundwork.Rendering.Tests.UserInterface|FullyQualifiedName~RendererFrameAdmissionTests|FullyQualifiedName~GroundFogFieldTests|FullyQualifiedName~NearLight',
    ),
    "Verify bounded loose-body fleet and collision equivalence": (
        'FullyQualifiedName~VolumePhysics|FullyQualifiedName~ManagedSha256',
        'FullyQualifiedName~VolumePhysics|FullyQualifiedName~VolumeStreamingMeshStrides|FullyQualifiedName~ManagedSha256',
    ),
    "Verify fixed-orbit CPU reference and conservative visibility": (
        'FullyQualifiedName~GpuOrbitalCaptureTraceTests"',
        'FullyQualifiedName~GpuOrbitalCaptureTraceTests|FullyQualifiedName~FrameMeasurementTraceTests|FullyQualifiedName~VolumeReadinessNotificationTests|FullyQualifiedName~ShadowGridTests"',
    ),
    "Verify opt-in native orbital command records on WARP": (
        'FullyQualifiedName~WarpNativeOrbitalCapture"',
        'FullyQualifiedName~WarpNativeOrbitalCapture|FullyQualifiedName~WarpFrameMeasurementPublishesLastFrameWithSharedPropQueries|FullyQualifiedName~WarpEditedTerrainRebaseRetiresTheMatchingCollisionRevision|FullyQualifiedName~PropCompactSelectionTests.CompactReferences|FullyQualifiedName~PropCompactSelectionTests.CompactSelectionAllocates|FullyQualifiedName~PropCompactSelectionTests.WarpCompactNative|FullyQualifiedName~PropPackedSelectionTests.Packed|FullyQualifiedName~PropPackedSelectionTests.WarpPackedNative"',
    ),
    "Verify authenticated Volume Aurora coverage and WARP fallback": (
        'FullyQualifiedName~VolumeAuroraSeamOracle|FullyQualifiedName~WarpPrecisePropPosition"',
        'FullyQualifiedName~VolumeAuroraSeamOracle|FullyQualifiedName~WarpPrecisePropPosition|FullyQualifiedName~SceneOutput|FullyQualifiedName~HeldOrbitalImage|FullyQualifiedName~HeldTerrainImage|FullyQualifiedName~VolumeTerrainReuse|FullyQualifiedName~TerrainGrain|FullyQualifiedName~GroundTextures|FullyQualifiedName~PropSurfaces|FullyQualifiedName~WarpLamp|FullyQualifiedName~WarpPlanetShows|FullyQualifiedName~ThePlanetHidesTheSun|FullyQualifiedName~APlanetNeedsItsOwnScene|FullyQualifiedName~SessionOrbitGeometry|FullyQualifiedName~WarpTerrainAppearance|FullyQualifiedName~RendererStopPreparation"',
    ),
    "Verify opt-in prop UV materials and native WARP readbacks": (
        'FullyQualifiedName~WarpPropMaterial|FullyQualifiedName~WarpPublicPropMaterialOwner"',
        'FullyQualifiedName~WarpPropMaterial|FullyQualifiedName~WarpPublicPropMaterialOwner|FullyQualifiedName~WarpFilteredTerrain|FullyQualifiedName~TerrainMipTailPreview|FullyQualifiedName~PropSunlight"',
    ),
}
for name, original in before.items():
    current = after[name]
    for key in ["if", "id", "timeout-minutes", "uses"]:
        assert scalar(original, key) == scalar(current, key), (name, key)
        checks += 1
    assert environment(original) == environment(current), (name, "environment")
    expected_commands = commands(original)
    if name in frame_filter_additions:
        old_filter, new_filter = frame_filter_additions[name]
        assert sum(command.count(old_filter) for command, _ in expected_commands) == 1, (name, "baseline filter must occur once")
        expected_commands = [(command.replace(old_filter, new_filter), failure_check)
                             for command, failure_check in expected_commands]
        assert sum(command.count(new_filter) for command, _ in commands(current)) == 1, (name, "new frame coverage required exactly once")
    if name == "Verify opt-in prop UV materials and native WARP readbacks":
        marker = "FullyQualifiedName~PropMaterialHandoffTests|"
        extended = marker + "FullyQualifiedName~Int01MaterialHandoffTests|FullyQualifiedName~Int01VisualCaptureTests|"
        assert sum(command.count(marker) for command, _ in expected_commands) == 1
        expected_commands = [(command.replace(marker, extended), failure_check)
                             for command, failure_check in expected_commands]
        assert sum(command.count(extended) for command, _ in commands(current)) == 1
    if name == "Verify bounded loose-body fleet and collision equivalence":
        # Add exactly one new-map proof without replacing any frozen legacy control.
        marker = "dotnet run --project benchmarks/Groundwork.LooseBodyPrototype -c Release --no-build --no-restore -- --writer-allocation-controls"
        positions = [index for index, (command, _) in enumerate(expected_commands) if command == marker]
        assert len(positions) == 1, "Frozen writer control must remain unique"
        expected_commands.insert(positions[0], (
            "dotnet run --project benchmarks/Groundwork.LooseBodyPrototype -c Release --no-build --no-restore -- --verify-only --reference-mesh --output artifacts/loose-body-prototype/reference-mesh.json",
            "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
        ))
    assert expected_commands == commands(current), (name, "test/run arguments or failure checks changed")
    checks += 2
    if name == "Retain authenticated Volume Aurora test observations":
        # Each shard writes its own results.
        assert original.count("volume-aurora.trx") == 1
        original = original.replace("volume-aurora.trx", "volume-aurora-*.trx")
    if scalar(original, "uses"):
        assert nonblank(original) == nonblank(current), (name, "action/artifact configuration")
        checks += 1

sharded = {name for name, step in after.items() if "Invoke-CiDotnetShards" in step}
assert sharded == {
    "Verify finite optical reference and animated aurora on WARP",
    "Verify bounded loose-body fleet and collision equivalence",
    "Verify revision-bound solid-core certificates and terrain edits",
    "Verify authenticated Volume Aurora coverage and WARP fallback",
}, "Unexpected sharded step"
for name in sharded:
    assert after[name].count("Invoke-CiDotnetShards $shards test ") == after[name].count("          $shards = @(") == 1, name
    checks += 1

protected = [
    "Verify bounded E0 native compute and persistent metadata on WARP",
    "Verify isolated diagnostic collision stage ledger",
    "Build shipping projects for the versioned package artifact",
    "Configure fresh package cache",
    "Validate solution, restore, build and test",
    "Verify WP17 prototype profiles and measurement bricks",
    "Require D3D12 WARP color, transform and depth readback",
    "Build unique packages and manifest",
    "Verify staging and reject tampering",
    "Isolated package consumer",
]
for name in protected:
    assert nonblank(before[name]) == nonblank(after[name]), (name, "protected contract changed")
    checks += 1
selector = after["Select affected projects"]
assert "git diff --name-only --no-renames $env:BASE_SHA HEAD" in selector
assert "if ($LASTEXITCODE -ne 0) { throw 'Cannot determine affected projects.' }" in selector
assert "Get-ValidationScope -Paths $paths -RepositoryRoot $PWD" in selector
assert "Invoke-CiBuildProjects" in after["Build affected projects"]
assert r"-split '\|'" in after["Build affected projects"]
for check in ["Test-ValidationScope.ps1", "Test-CiBuild.ps1", "Test-WorkflowContracts.py"]:
    assert check in after["Verify CI orchestration contracts"], check
    checks += 1
assert baseline(".github/workflows/shared-gpu-contract.yml") == (ROOT / ".github/workflows/shared-gpu-contract.yml").read_text(encoding="utf-8-sig"), "Cross-platform vector workflow changed"
nightly_text = (ROOT / ".github/workflows/nightly-full-validation.yml").read_text(encoding="utf-8-sig")
nightly = steps(nightly_text)
milestone_only = {name for name, step in after.items() if scalar(step, "if") == "inputs.mode == 'milestone'"}
assert milestone_only <= nightly.keys(), "Nightly run misses a milestone-only step"
for name in sorted(milestone_only):
    expected = re.sub(r"^        if: [^\n]*\n", "", after[name], flags=re.MULTILINE)
    assert nonblank(expected) == nonblank(nightly[name]), (name, "nightly step differs from the milestone run")
    checks += 1
assert scalar(nightly["Upload test results"], "if") == "always()", "Failed nightly evidence must be retained"
assert re.search(r"^permissions:\n  actions: read\n  contents: read\n\n", nightly_text, re.MULTILINE), "Nightly permissions must stay read-only"
assert re.search(r"^  schedule:\n    - cron: ", nightly_text, re.MULTILINE), "Nightly schedule removed"
for forbidden in ["continue-on-error", "dotnet pack", "Build, package and integrity checks"]:
    assert forbidden not in nightly_text, (forbidden, "not allowed in the nightly run")
checks += 6
for filename in ["archive-pinned-package.yml", "archive-immutable-pinned-package.yml"]:
    assert not (ROOT / ".github/workflows" / filename).exists(), "Completed one-shot archive definition remains"
print(f"PASS: {checks} workflow contracts; original test/run commands, gates, native custody and all delivery modes preserved.")
