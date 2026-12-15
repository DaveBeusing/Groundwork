using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

// CPU simulation and HLSL compilation only. No native execution entry point or resource owner.
public sealed unsafe partial class NativeSceneE0Tests
{
    [TestMethod]
    public void E2BinLocalContractsPreserveE1OrderAndFallback()
    {
        foreach (var count in new[] { 1, 95, 96, 127, 128, 129, 1536, E1Maximum })
        foreach (var batches in new[] { 1, 16, 64 })
        {
            if (count % batches != 0) continue;
            var fixture = new E1Fixture(count, batches);
            foreach (var camera in new[] { 0f, 1f, 1.9f, 4f })
            {
                fixture.Camera = camera; E2Check(fixture);
            }
            fixture.Camera = 4;
            E1Fixture.W(fixture.Initial, fixture.Bounds, BitConverter.SingleToUInt32Bits(float.NaN)); E2Check(fixture);
            E1Fixture.W(fixture.Initial, fixture.Bounds, fixture.InitialXBits);
            E1Fixture.W(fixture.Initial, 80, 2); E2Check(fixture); // Stale leaf invalidates rejecting parent.
            fixture.Revision = 2; fixture.Camera = 1; E2Check(fixture); // Accepted replacement generation.
            fixture.FaultBatch = (uint)batches - 1; fixture.CapacityPerBatch = 0;
            fixture.Camera = 0; E2Check(fixture);
            fixture.Saturated = 1; fixture.Camera = 4; E2Check(fixture); // Saturation even when empty.
            fixture.Revision = 1; fixture.FaultBatch = uint.MaxValue; fixture.Saturated = 0;
            E1Fixture.W(fixture.Initial, 80, 1);
            for (var slot = 0; slot < count; slot++)
                E1Fixture.W(fixture.Initial, fixture.Bounds + slot * 32 + 12, BitConverter.SingleToUInt32Bits(16f));
            for (var node = 0; node < fixture.Nodes; node++)
                for (var axis = 0; axis < 3; axis++)
                    E1Fixture.W(fixture.Initial, fixture.Hierarchy + node * 64 + 16 + axis * 4, BitConverter.SingleToUInt32Bits(16f));
            fixture.Camera = 0; E2Check(fixture);
            Assert.IsTrue(fixture.Counts.All(value => value == (uint)fixture.PerBatch), "Explicit full-view control.");
            fixture.Camera = 100; E2Check(fixture);
            Assert.IsTrue(fixture.Counts.All(value => value == 0), "Explicit empty-view control.");
        }
        foreach (var entry in new[] { "binLocal", "finalizeBins" })
        {
            var shader = CompileIndirect(E2Compute, entry, "cs_5_1");
            try { Assert.IsTrue(shader != null); } finally { if (shader != null) shader->Release(); }
        }
    }

    private static void E2Check(E1Fixture fixture)
    {
        fixture.Select(fixture.Oracle); // Existing ordered scalar hierarchy oracle; not E2 scan simulation.
        const uint poison = 0xa5a5a5a5;
        var scratch = new uint[fixture.Count + 192 * 2 + 96 + 16]; Array.Fill(scratch, poison);
        var references = new ulong[fixture.Count + 8]; Array.Fill(references, 0xa5a5a5a5a5a5a5a5UL);
        var arguments = new uint[fixture.Batches * 5 + 16]; Array.Fill(arguments, poison);
        var status = new uint[fixture.Batches * 4 + 16]; Array.Fill(status, poison);
        for (var batch = 0; batch < fixture.Batches; batch++)
        {
            var coarse = new bool[fixture.Nodes];
            var first = batch * fixture.PerBatch; var end = first + fixture.PerBatch;
            for (var node = first / 256; node <= (end - 1) / 256; node++) coarse[node] = E2Parent(fixture, node);
            bool Keep(int slot) => coarse[slot / 256] && fixture.Visible(slot);
            var counts = new uint[256]; var prior = new uint[256];
            for (var lane = 0; lane < 256; lane++)
            {
                var low = first + lane * fixture.PerBatch / 256;
                var high = first + (lane + 1) * fixture.PerBatch / 256;
                Assert.IsLessThanOrEqualTo(96, high - low);
                for (var slot = low; slot < high; slot++) if (Keep(slot)) counts[lane]++;
            }
            var local = counts.ToArray();
            for (var step = 1; step < 256; step <<= 1)
            {
                counts.CopyTo(prior, 0);
                for (var lane = step; lane < 256; lane++) counts[lane] = prior[lane] + prior[lane - step];
            }
            var total = counts[255]; var full = total > (fixture.FaultBatch == batch ? fixture.CapacityPerBatch : (uint)fixture.PerBatch) ||
                fixture.FaultBatch == batch && fixture.Saturated != 0;
            var selected = full ? (uint)fixture.PerBatch : total; var at = fixture.Count + batch * 4;
            scratch[at] = fixture.FaultBatch == batch && fixture.Saturated != 0 ? uint.MaxValue : total;
            scratch[at + 1] = full ? 1u : 0u; scratch[at + 2] = selected; scratch[at + 3] = selected == 0 ? 0u : 1u;
            for (var lane = 0; lane < 256; lane++)
            {
                var low = first + lane * fixture.PerBatch / 256;
                var high = first + (lane + 1) * fixture.PerBatch / 256;
                var rank = counts[lane] - local[lane];
                for (var slot = low; slot < high; slot++)
                    if (Keep(slot) && !full) references[first + rank++] = (1UL << 32) | (uint)slot;
            }
        }
        // Reverse finalize order: each group reads only immutable scratch, never another group's status.
        var immutable = scratch.ToArray();
        for (var batch = fixture.Batches - 1; batch >= 0; batch--)
        {
            var at = fixture.Count + batch * 4; var full = scratch[at + 1] != 0;
            if (full)
                for (var slot = batch * fixture.PerBatch; slot < (batch + 1) * fixture.PerBatch; slot++)
                    references[slot] = (1UL << 32) | (uint)slot;
            for (var word = 0; word < 4; word++) status[batch * 4 + word] = scratch[at + word];
            var args = batch * 5; arguments[args] = (uint)fixture.IndexCount; arguments[args + 1] = scratch[at + 2];
            arguments[args + 2] = E1Fixture.Read(fixture.Current, fixture.Geometry + 32);
            arguments[args + 3] = 0; arguments[args + 4] = 0;
            var expectedFull = fixture.FaultBatch == batch && fixture.Saturated != 0 ||
                fixture.Counts[batch] > (fixture.FaultBatch == batch ? fixture.CapacityPerBatch : (uint)fixture.PerBatch);
            var selected = expectedFull ? (uint)fixture.PerBatch : fixture.Counts[batch];
            Assert.AreEqual(expectedFull ? 1u : 0u, status[batch * 4 + 1]);
            Assert.AreEqual(fixture.FaultBatch == batch && fixture.Saturated != 0 ? uint.MaxValue : fixture.Counts[batch], status[batch * 4]);
            Assert.AreEqual(selected, status[batch * 4 + 2]); Assert.AreEqual(selected == 0 ? 0u : 1u, status[batch * 4 + 3]);
            Assert.AreEqual(selected, arguments[args + 1]); Assert.AreEqual((uint)fixture.VertexCount * 8, arguments[args + 2]);
            for (var rank = 0; rank < selected; rank++)
            {
                var index = batch * fixture.PerBatch + rank;
                Assert.AreEqual(expectedFull ? (1UL << 32) | (uint)index : fixture.Oracle[index], references[index]);
            }
            // No writes outside consumed references, including empty bins.
            for (var rank = (int)selected; rank < fixture.PerBatch; rank++)
                Assert.AreEqual(0xa5a5a5a5a5a5a5a5UL, references[batch * fixture.PerBatch + rank]);
        }
        CollectionAssert.AreEqual(immutable, scratch);
        for (var at = 0; at < fixture.Count; at++) Assert.AreEqual(poison, scratch[at]);
        for (var at = fixture.Count; at < references.Length; at++) Assert.AreEqual(0xa5a5a5a5a5a5a5a5UL, references[at]);
        for (var at = fixture.Batches * 5; at < arguments.Length; at++) Assert.AreEqual(poison, arguments[at]);
        for (var at = fixture.Batches * 4; at < status.Length; at++) Assert.AreEqual(poison, status[at]);
        for (var at = fixture.Count + fixture.Batches * 4; at < scratch.Length; at++) Assert.AreEqual(poison, scratch[at]);
    }

    private static bool E2Parent(E1Fixture fixture, int node)
    {
        var bytes = fixture.Current; var at = fixture.Hierarchy + node * 64;
        var p = new Vector3(E1Fixture.ReadFloat(bytes, at) - fixture.Camera, E1Fixture.ReadFloat(bytes, at + 4), E1Fixture.ReadFloat(bytes, at + 8));
        var e = new Vector3(E1Fixture.ReadFloat(bytes, at + 16), E1Fixture.ReadFloat(bytes, at + 20), E1Fixture.ReadFloat(bytes, at + 24));
        var keep = !float.IsFinite(p.X + p.Y + p.Z + e.X + e.Y + e.Z) || Math.Min(e.X, Math.Min(e.Y, e.Z)) < 0 ||
            Math.Abs(p.X) <= 1 + e.X && Math.Abs(p.Y) <= 1 + e.Y && p.Z >= -e.Z && p.Z <= 1 + e.Z;
        for (var slot = node * 256; !keep && slot < Math.Min(fixture.Count, (node + 1) * 256); slot++)
        {
            var scene = 32 + slot * 64; var bounds = fixture.Bounds + slot * 32;
            var changed = E1Fixture.Read(bytes, scene + 48);
            keep = E1Fixture.Read(bytes, scene) != (uint)slot + 1 || E1Fixture.Read(bytes, scene + 4) != 1 ||
                changed == 0 || changed > fixture.Revision || !float.IsFinite(E1Fixture.ReadFloat(bytes, bounds)) ||
                !float.IsFinite(E1Fixture.ReadFloat(bytes, bounds + 4)) || !float.IsFinite(E1Fixture.ReadFloat(bytes, bounds + 8)) ||
                !float.IsFinite(E1Fixture.ReadFloat(bytes, bounds + 12)) || E1Fixture.ReadFloat(bytes, bounds + 12) < 0;
        }
        return keep;
    }

    // Same E1 resource registers, constants, reference ranges, status/arguments ABI.
    // Candidate entrypoints are compilation-only; no host dispatches them.
    private const string E2Compute = """
        ByteAddressBuffer scene:register(t0);ByteAddressBuffer fallback:register(t1);
        RWByteAddressBuffer scratch:register(u0);RWByteAddressBuffer refs:register(u1);
        RWByteAddressBuffer args:register(u2);RWByteAddressBuffer status:register(u3);
        cbuffer Limits:register(b0) {uint active;uint perBatch;uint groupsPerBatch;uint groups;uint boundsAt;uint transformsAt;uint hierarchyAt;uint revision;uint cameraBits;uint indices;uint capacity;uint faultBatch;uint saturated;uint fused;};
        groupshared uint scan[256];groupshared uint parentKeep[96];
        bool valid(uint slot){uint changed=scene.Load(80+slot*64);return scene.Load(32+slot*64)==slot+1 && scene.Load(36+slot*64)==1 && changed!=0 && changed<=revision;}
        bool safe(uint slot){float4 b=asfloat(scene.Load4(boundsAt+slot*32));return valid(slot)&&all(isfinite(b))&&b.w>=0;}
        bool leaf(uint slot){float4 b=asfloat(scene.Load4(boundsAt+slot*32));b.x-=asfloat(cameraBits);if(!valid(slot)||!all(isfinite(b))||b.w<0)return true;return all(abs(b.xy)<=1+b.w)&&b.z>=-b.w&&b.z<=1+b.w;}
        bool parent(uint node){
            float3 p=asfloat(scene.Load3(hierarchyAt+node*64));p.x-=asfloat(cameraBits);float3 e=asfloat(scene.Load3(hierarchyAt+node*64+16));
            bool keep=!all(isfinite(p))||!all(isfinite(e))||any(e<0)||all(abs(p.xy)<=1+e.xy)&&p.z>=-e.z&&p.z<=1+e.z;
            for(uint slot=node*256;!keep&&slot<min(active,(node+1)*256);slot++)if(!safe(slot))keep=true;
            return keep;
        }
        [numthreads(256,1,1)]void binLocal(uint lane:SV_GroupIndex,uint3 group:SV_GroupID){
            uint batch=group.x;if(batch>=active/perBatch)return;
            uint first=batch*perBatch;uint end=first+perBatch;uint nodes=(active+255)/256;
            if(lane<nodes)parentKeep[lane]=(lane*256<end&&(lane+1)*256>first)?(parent(lane)?1:0):0;
            GroupMemoryBarrierWithGroupSync();
            uint low=first+lane*perBatch/256;uint high=first+(lane+1)*perBatch/256;uint local=0;
            for(uint slot=low;slot<high;slot++)if(parentKeep[slot/256]!=0&&leaf(slot))local++;
            scan[lane]=local;GroupMemoryBarrierWithGroupSync();
            for(uint step=1;step<256;step<<=1){uint add=lane>=step?scan[lane-step]:0;GroupMemoryBarrierWithGroupSync();scan[lane]+=add;GroupMemoryBarrierWithGroupSync();}
            uint total=scan[255];bool full=total>(batch==faultBatch?capacity:perBatch)||(batch==faultBatch&&saturated!=0);
            if(lane==0){uint selected=full?perBatch:total;scratch.Store4(active*4+batch*16,uint4(batch==faultBatch&&saturated!=0?0xffffffff:total,full?1:0,selected,selected!=0?1:0));}
            uint rank=scan[lane]-local;
            for(uint slot=low;slot<high;slot++)if(parentKeep[slot/256]!=0&&leaf(slot)&&!full){refs.Store2((first+rank)*8,uint2(slot,1));rank++;}
        }
        // Requires the existing inter-dispatch UAV barriers. All provisional data is immutable.
        // No group reads Status while another group writes it; no global spin or completion counter.
        [numthreads(256,1,1)]void finalizeBins(uint lane:SV_GroupIndex,uint3 group:SV_GroupID){
            uint batch=group.x;if(batch>=active/perBatch)return;
            uint4 result=scratch.Load4(active*4+batch*16);uint first=batch*perBatch;
            uint low=first+lane*perBatch/256;uint high=first+(lane+1)*perBatch/256;
            if(result.y!=0)for(uint slot=low;slot<high;slot++)refs.Store2(slot*8,fallback.Load2(slot*8));
            if(lane==0){status.Store4(batch*16,result);uint geometry=32+active*96;
                args.Store4(batch*20,uint4(indices,result.z,scene.Load(geometry+32),0));args.Store(batch*20+16,0);}
        }
        """;
}
