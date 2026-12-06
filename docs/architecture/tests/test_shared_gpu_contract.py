"""Offline G01-G03 specification vectors; no runtime imports or GPU execution."""
import math
import unittest

U32 = (1 << 32) - 1


def identity(slot, generation, nullable=False):
    if not all(type(v) is int for v in (slot, generation)):
        return False
    return ((nullable and (slot, generation) == (0, 0))
            or (0 < slot <= U32 and 0 < generation <= U32))


def next_generation(generation):
    if not 0 < generation < U32:
        raise ValueError("exhausted slot must retire; no wrap")
    return generation + 1


def fits(first, count, capacity):
    return (all(type(v) is int for v in (first, count, capacity))
            and 0 <= capacity <= U32 and 0 <= first <= capacity
            and 0 <= count <= capacity - first)


def geometry(offset, length, stride, count, backing):
    return (stride in (2, 4) and fits(offset, length, backing)
            and offset % stride == 0 and length % stride == 0
            and type(count) is int and 0 <= count <= length // stride)


def delta(base, acknowledged, revision, ranges, capacity, range_cap):
    if base != acknowledged or revision <= base or len(ranges) > range_cap:
        raise ValueError("bounded full resynchronization required")
    if any(not fits(a, n, capacity) or n == 0 for a, n in ranges):
        raise ValueError("invalid changed range")
    result = []
    for first, count in sorted(ranges):
        end = first + count
        if result and first <= sum(result[-1]):
            a, n = result[-1]
            result[-1] = (a, max(a + n, end) - a)
        else:
            result.append((first, count))
    return result


def eligible_for_rejection(center, radius, current, proof, opaque,
                           cut=False, rebase=False):
    return (len(center) == 3 and all(math.isfinite(x) for x in center)
            and math.isfinite(radius) and radius >= 0
            and current == proof and opaque and not cut and not rebase)


def path(capabilities, qualified, in_envelope, ready):
    return ("compute-indirect" if {"compute", "uav", "indirect"} <= capabilities
            and qualified and in_envelope and ready else "cpu-indexed")


def overflow_plan(candidates, capacity, fallback_capacity):
    if not all(type(v) is int and 0 <= v <= U32
               for v in (candidates, capacity, fallback_capacity)):
        raise ValueError("invalid count")
    if candidates <= capacity:
        return "compact", candidates
    if candidates <= fallback_capacity:
        return "complete-fallback", candidates
    return "cpu-before-dispatch", candidates


def coverage(parent, children, ready, seams, current, parent_ready=True):
    if (len(children) == len(ready) == 4 and all(ready) and seams
            and all(key == current for key in children)):
        return "children"
    return "parent" if parent_ready and parent == current else "existing-recovery"


class ContractVectors(unittest.TestCase):
    def test_identity_null_and_exhaustion(self):
        for pair in ((0, 1), (1, 0), (-1, 2), (U32+1, 1), (True, 1)):
            self.assertFalse(identity(*pair, nullable=True))
        self.assertFalse(identity(0, 0))
        self.assertTrue(identity(0, 0, nullable=True))
        self.assertTrue(identity(31, next_generation(8)))
        self.assertEqual(next_generation(U32-1), U32)
        with self.assertRaises(ValueError):
            next_generation(U32)

    def test_checked_range_boundary(self):
        for case in ((0, 0, 0), (0, U32, U32), (U32, 0, U32)):
            self.assertTrue(fits(*case))
        for case in ((U32, 1, U32), (1, U32, U32), (-1, 1, U32),
                     (0, 1, U32+1), (0, -1, 10)):
            self.assertFalse(fits(*case))

    def test_index_view_formats_and_malformed_geometry(self):
        for stride in (2, 4):
            self.assertTrue(geometry(64, 48, stride, 48//stride, 112))
        for case in ((3, 8, 2, 4, 12), (0, 7, 4, 1, 8), (8, 8, 2, 4, 15),
                     (0, 8, 2, 5, 8), (0, 8, 3, 2, 8),
                     (U32-1, 8, 2, 4, U32)):
            self.assertFalse(geometry(*case))

    def test_delta_preserves_exact_changed_coverage(self):
        source = [(8, 2), (1, 2), (3, 5), (2, 1), (12, 1)]
        actual = delta(7, 7, 8, source, 16, 5)
        self.assertEqual(actual, [(1, 9), (12, 1)])
        self.assertEqual({i for a, n in actual for i in range(a, a+n)},
                         {i for a, n in source for i in range(a, a+n)})

    def test_stale_base_revision_and_range_overflow_never_drop_updates(self):
        for base, acknowledged, revision in ((6, 7, 8), (7, 7, 7), (7, 7, 6)):
            with self.assertRaises(ValueError):
                delta(base, acknowledged, revision, [(1, 1)], 8, 1)
        for ranges, cap in (([(0, 1), (2, 1)], 1), ([(7, 2)], 1),
                            ([(0, 0)], 1)):
            with self.assertRaises(ValueError):
                delta(7, 7, 8, ranges, 8, cap)

    def test_proof_world_epoch_edit_material_invalidation(self):
        key = ("world-a", 1, 8, 3, 4, 5)
        self.assertTrue(eligible_for_rejection((0, 0, 0), 1, key, key, True))
        for index, value in enumerate(("world-b", 2, 9, 4, 5, 6)):
            stale = list(key)
            stale[index] = value
            self.assertFalse(eligible_for_rejection((0, 0, 0), 1, key,
                                                    tuple(stale), True))

    def test_unsafe_bounds_unknown_opacity_cuts_rebases_fail_open(self):
        for center, radius in (((math.nan, 0, 0), 1), ((0, math.inf, 0), 1),
                               ((0, 0, 0), -1), ((0, 0, 0), math.inf)):
            self.assertFalse(eligible_for_rejection(center, radius, 1, 1, True))
        self.assertFalse(eligible_for_rejection((0, 0, 0), 1, 1, 1, False))
        for flags in ({"cut": True}, {"rebase": True}):
            self.assertFalse(eligible_for_rejection((0, 0, 0), 1, 1, 1, True,
                                                    **flags))

    def test_capability_profile_workload_residency_each_required(self):
        caps = {"compute", "uav", "indirect"}
        self.assertEqual(path(caps, True, True, True), "compute-indirect")
        for missing in caps:
            self.assertEqual(path(caps-{missing}, True, True, True), "cpu-indexed")
        for flags in ((False, True, True), (True, False, True), (True, True, False)):
            self.assertEqual(path(caps, *flags), "cpu-indexed")

    def test_overflow_complete_fallback_or_preflight_cpu(self):
        for count in (0, 8):
            self.assertEqual(overflow_plan(count, 8, 0), ("compact", count))
        for count in (9, U32):
            self.assertEqual(overflow_plan(count, 8, count),
                             ("complete-fallback", count))
            self.assertEqual(overflow_plan(count, 8, count-1),
                             ("cpu-before-dispatch", count))
        with self.assertRaises(ValueError):
            overflow_plan(U32+1, 8, U32)

    def test_independent_batch_overflow(self):
        self.assertEqual([overflow_plan(n, 8, 10)[0] for n in (3, 9, 8)],
                         ["compact", "complete-fallback", "compact"])

    def test_throttled_cancelled_children_keep_ready_parent(self):
        key = ("world", 8)
        for readiness in ((True, True, True, False), (False,)*4):
            self.assertEqual(coverage(key, [key]*4, readiness, True, key), "parent")

    def test_seams_and_complete_current_children_required(self):
        key, stale = ("world", 8), ("world", 7)
        self.assertEqual(coverage(key, [key]*3+[stale], [True]*4, True, key), "parent")
        self.assertEqual(coverage(key, [key]*4, [True]*4, False, key), "parent")
        self.assertEqual(coverage(key, [key]*4, [True]*4, True, key), "children")

    def test_current_but_unavailable_parent_uses_recovery(self):
        key = ("world", 8)
        self.assertEqual(coverage(key, [key]*4, [False]*4, True, key,
                                  parent_ready=False), "existing-recovery")

    def test_destructive_edit_never_reuses_stale_parent(self):
        old, current = ("world", 7), ("world", 8)
        self.assertEqual(coverage(old, [current]*3+[old], [True]*4, True, current),
                         "existing-recovery")
        self.assertEqual(coverage(old, [current]*4, [True]*4, True, current),
                         "children")


if __name__ == "__main__":
    unittest.main(verbosity=2)

