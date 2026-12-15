namespace Groundwork.Rendering.D3D12.Tests;

// Contract/model and CPU shader compilation only; no native entry point or execution grant.
public sealed unsafe partial class NativeSceneE0Tests
{
    private const int E3ChunkCells = 192;
    private const uint E3Poison = 0xa5a5a5a5;
    private const ulong E3PoisonReference = 0xa5a5a5a5a5a5a5a5;

    private static string E3Shader()
    {
        const string marker = "[numthreads(256,1,1)]void binLocal";
        var first = E2Compute.IndexOf(marker, StringComparison.Ordinal);
        if (first < 0 || first != E2Compute.LastIndexOf(marker, StringComparison.Ordinal))
            throw new InvalidOperationException("Unique unchanged E2 prelude boundary required.");
        return E2Compute[..first] + E3Kernels;
    }

    [TestMethod]
    public void E3ChunkStagingContractsPreserveE1OrderAndFallback()
    {
        foreach (var count in new[] { 1, 95, 96, 127, 128, 129, 193, 385, 1536, 193 * 16, 385 * 16, 193 * 64, E1Maximum })
        foreach (var bins in new[] { 1, 16, 64 })
        {
            if (count % bins != 0) continue;
            var f = new E1Fixture(count, bins);
            foreach (var camera in new[] { 0f, 1f, 1.9f, 4f }) { f.Camera = camera; E3Check(f); }
            f.Camera = 4;
            E1Fixture.W(f.Initial, f.Bounds, BitConverter.SingleToUInt32Bits(float.NaN)); E3Check(f);
            E1Fixture.W(f.Initial, f.Bounds, f.InitialXBits); E1Fixture.W(f.Initial, 80, 2); E3Check(f);
            f.Revision = 2; f.Camera = 1; E3Check(f);
            f.FaultBatch = (uint)bins - 1; f.CapacityPerBatch = 0; f.Camera = 0; E3Check(f);
            f.Saturated = 1; f.Camera = 4; E3Check(f);
            f.Revision = 1; E1Fixture.W(f.Initial, 80, 1); f.FaultBatch = uint.MaxValue; f.Saturated = 0;
            E3Full(f); E3Check(f);
            Assert.IsTrue(f.Counts.All(value => value == (uint)f.PerBatch), "Explicit full control.");
            f.Camera = 100; E3Check(f); Assert.IsTrue(f.Counts.All(value => value == 0), "Explicit empty control.");
        }
        var shaderText = E3Shader();
        foreach (var entry in new[] { "stageChunks", "finalizeChunks" })
        {
            var shader = CompileIndirect(shaderText, entry, "cs_5_1");
            try { Assert.IsTrue(shader != null); } finally { if (shader != null) shader->Release(); }
        }
    }

    [TestMethod]
    public void E3ChunkStagingRejectsMalformedPayloadAndRetainsParentProof()
    {
        var f = new E1Fixture(1536, 1) { Camera = 4 };
        E1Fixture.W(f.Initial, f.Bounds + 12, BitConverter.SingleToUInt32Bits(16f));
        Assert.IsTrue(f.Visible(0)); Assert.IsFalse(E2Parent(f, 0));
        // Synthetic inconsistent proof context: an unsafe child outside chunk0 but in its
        // same 256-leaf parent must revoke rejection for the first chunk as well.
        E1Fixture.W(f.Initial, f.Bounds + 220 * 32, BitConverter.SingleToUInt32Bits(float.NaN));
        Assert.IsTrue(E2Parent(f, 0)); E3Check(f);
        Assert.IsTrue(f.Oracle.Take((int)f.Counts[0]).Contains(1UL << 32), "Out-of-chunk unsafe child lost first-chunk reference.");
        var corrupted = new E1Fixture(E1Maximum, 16); E3Full(corrupted);
        E3Check(corrupted, malformed: 1); // Poisoned count exceeds chunk capacity: never read its payload.
        E3Check(corrupted, malformed: 2); // Valid count but poisoned slot ID: complete bin fallback before reference loads.
    }

    private static void E3Full(E1Fixture f)
    {
        f.Camera = 0;
        for (var slot = 0; slot < f.Count; slot++) E1Fixture.W(f.Initial, f.Bounds + slot * 32 + 12, BitConverter.SingleToUInt32Bits(16f));
        for (var node = 0; node < f.Nodes; node++) for (var axis = 0; axis < 3; axis++)
            E1Fixture.W(f.Initial, f.Hierarchy + node * 64 + 16 + axis * 4, BitConverter.SingleToUInt32Bits(16f));
    }

    private static void E3Check(E1Fixture f, int malformed = 0)
    {
        f.Select(f.Oracle); // Independent existing scalar hierarchy/leaf/stable-order oracle.
        var chunks = (f.PerBatch + E3ChunkCells - 1) / E3ChunkCells; var totalChunks = f.Batches * chunks;
        Assert.IsLessThanOrEqualTo(128, totalChunks);
        Assert.IsLessThanOrEqualTo(1536, f.Batches * 16 + totalChunks * 4);
        var countsAt = f.Count + f.Batches * 4;
        var scratch = new uint[f.Count + 192 * 2 + 96 + 16]; Array.Fill(scratch, E3Poison);
        var refs = new ulong[f.Count + 8]; Array.Fill(refs, E3PoisonReference);
        var status = new uint[f.Batches * 4 + 16]; Array.Fill(status, E3Poison);
        var args = new uint[f.Batches * 5 + 16]; Array.Fill(args, E3Poison);
        var classified = new byte[f.Count]; var expectedStaging = new uint[f.Count]; Array.Fill(expectedStaging, E3Poison);
        for (var group = 0; group < totalChunks; group++)
        {
            var bin = group / chunks; var first = bin * f.PerBatch + group % chunks * E3ChunkCells;
            var cap = Math.Min(E3ChunkCells, (bin + 1) * f.PerBatch - first);
            var parent0 = first / 256; var parent1 = (first + cap - 1) / 256;
            var keep0 = E2Parent(f, parent0); var keep1 = parent1 != parent0 && E2Parent(f, parent1);
            var keep = new uint[256]; var scan = new uint[256]; var prior = new uint[256];
            for (var lane = 0; lane < cap; lane++)
            {
                var slot = first + lane; classified[slot]++;
                keep[lane] = (slot / 256 == parent0 ? keep0 : keep1) && f.Visible(slot) ? 1u : 0u;
            }
            keep.CopyTo(scan, 0);
            for (var step = 1; step < 256; step <<= 1)
            {
                scan.CopyTo(prior, 0);
                for (var lane = step; lane < 256; lane++) scan[lane] = prior[lane] + prior[lane - step];
            }
            scratch[countsAt + group] = scan[255]; uint selected = 0;
            for (var lane = 0; lane < cap; lane++) if (keep[lane] != 0)
            {
                scratch[first + scan[lane] - 1] = (uint)(first + lane);
                expectedStaging[first + selected++] = (uint)(first + lane);
            }
        }
        Assert.IsTrue(classified.All(value => value == 1), "Every leaf classified once, with cached keep flag.");
        CollectionAssert.AreEqual(expectedStaging, scratch.Take(f.Count).ToArray());
        Assert.IsTrue(refs.All(value => value == E3PoisonReference), "Stage1 must not write final references.");
        if (malformed == 1) scratch[countsAt] = uint.MaxValue;
        if (malformed == 2) { Assert.IsGreaterThan(0u, scratch[countsAt]); scratch[0] = uint.MaxValue; }
        var immutable = scratch.ToArray();
        for (var bin = f.Batches - 1; bin >= 0; bin--)
        {
            var counts = new uint[chunks]; var prefix = new uint[chunks]; uint total = 0; var invalid = false;
            var first = bin * f.PerBatch;
            for (var chunk = 0; chunk < chunks; chunk++)
            {
                var cap = Math.Min(E3ChunkCells, f.PerBatch - chunk * E3ChunkCells);
                var n = scratch[countsAt + bin * chunks + chunk];
                if (n > cap) { invalid = true; n = 0; }
                counts[chunk] = n; prefix[chunk] = total; total += n;
                for (var rank = 0; rank < n; rank++)
                {
                    var slot = scratch[first + chunk * E3ChunkCells + rank];
                    if (slot < first + chunk * E3ChunkCells || slot >= first + chunk * E3ChunkCells + cap) invalid = true;
                }
            }
            var full = invalid || total > (f.FaultBatch == bin ? f.CapacityPerBatch : (uint)f.PerBatch) || f.FaultBatch == bin && f.Saturated != 0;
            var selected = full ? (uint)f.PerBatch : total;
            var at = bin * 4; status[at] = invalid || f.FaultBatch == bin && f.Saturated != 0 ? uint.MaxValue : total;
            status[at + 1] = full ? 1u : 0u; status[at + 2] = selected; status[at + 3] = selected == 0 ? 0u : 1u;
            for (var word = 0; word < 4; word++) scratch[f.Count + at + word] = status[at + word];
            if (full) for (var i = 0; i < f.PerBatch; i++) refs[first + i] = (1UL << 32) | (uint)(first + i);
            else for (var chunk = 0; chunk < chunks; chunk++) for (var rank = 0; rank < counts[chunk]; rank++)
                refs[first + prefix[chunk] + rank] = (1UL << 32) | scratch[first + chunk * E3ChunkCells + rank];
            var a = bin * 5; args[a] = (uint)f.IndexCount; args[a + 1] = selected; args[a + 2] = E1Fixture.Read(f.Current, f.Geometry + 32); args[a + 3] = 0; args[a + 4] = 0;
            var expectedBad = malformed != 0 && bin == 0;
            var expectedFull = expectedBad || f.FaultBatch == bin && f.Saturated != 0 || f.Counts[bin] > (f.FaultBatch == bin ? f.CapacityPerBatch : (uint)f.PerBatch);
            var expectedSelected = expectedFull ? (uint)f.PerBatch : f.Counts[bin];
            Assert.AreEqual(expectedBad || f.FaultBatch == bin && f.Saturated != 0 ? uint.MaxValue : f.Counts[bin], status[at]);
            Assert.AreEqual(expectedFull ? 1u : 0u, status[at + 1]); Assert.AreEqual(expectedSelected, status[at + 2]);
            Assert.AreEqual(expectedSelected == 0 ? 0u : 1u, status[at + 3]); Assert.AreEqual(expectedSelected, args[a + 1]);
            Assert.AreEqual((uint)f.VertexCount * 8, args[a + 2]);
            for (var rank = 0; rank < expectedSelected; rank++)
                Assert.AreEqual(expectedFull ? (1UL << 32) | (uint)(first + rank) : f.Oracle[first + rank], refs[first + rank]);
            for (var rank = (int)expectedSelected; rank < f.PerBatch; rank++) Assert.AreEqual(E3PoisonReference, refs[first + rank]);
        }
        for (var i = 0; i < f.Count; i++) Assert.AreEqual(immutable[i], scratch[i], "Staged payload changed in Finalize.");
        for (var i = countsAt; i < countsAt + totalChunks; i++) Assert.AreEqual(immutable[i], scratch[i], "Chunk counts changed in Finalize.");
        for (var i = countsAt + totalChunks; i < scratch.Length; i++) Assert.AreEqual(E3Poison, scratch[i]);
        for (var i = f.Count; i < refs.Length; i++) Assert.AreEqual(E3PoisonReference, refs[i]);
        for (var i = f.Batches * 4; i < status.Length; i++) Assert.AreEqual(E3Poison, status[i]);
        for (var i = f.Batches * 5; i < args.Length; i++) Assert.AreEqual(E3Poison, args[i]);
    }

    private const string E3Kernels = """
        groupshared uint chunkCounts[128];groupshared uint chunkPrefix[128];groupshared uint malformed;
        uint chunksPerBin(){return (perBatch+191)/192;}
        uint countAt(){return active*4+(active/perBatch)*16;}
        [numthreads(256,1,1)]void stageChunks(uint lane:SV_GroupIndex,uint3 group:SV_GroupID){
            uint chunks=chunksPerBin();uint bin=group.x/chunks;if(bin>=active/perBatch)return;
            uint first=bin*perBatch+(group.x%chunks)*192;uint cap=min(192,(bin+1)*perBatch-first);
            uint p0=first/256;uint p1=(first+cap-1)/256;
            if(lane==0)parentKeep[0]=parent(p0)?1:0;
            if(lane==1){parentKeep[1]=0;if(p1!=p0)parentKeep[1]=parent(p1)?1:0;}
            GroupMemoryBarrierWithGroupSync();
            uint slot=first+lane;uint keep=0;
            if(lane<cap)if((slot/256==p0?parentKeep[0]:parentKeep[1])!=0&&leaf(slot))keep=1;
            scan[lane]=keep;GroupMemoryBarrierWithGroupSync();
            for(uint step=1;step<256;step<<=1){uint add=lane>=step?scan[lane-step]:0;GroupMemoryBarrierWithGroupSync();scan[lane]+=add;GroupMemoryBarrierWithGroupSync();}
            if(keep!=0)scratch.Store((first+scan[lane]-1)*4,slot);
            if(lane==255)scratch.Store(countAt()+group.x*4,scan[lane]);
        }
        // Existing inter-dispatch UAV ordering is required by any later separately admitted host.
        [numthreads(256,1,1)]void finalizeChunks(uint lane:SV_GroupIndex,uint3 group:SV_GroupID){
            uint bin=group.x;if(bin>=active/perBatch)return;uint chunks=chunksPerBin();uint first=bin*perBatch;
            if(lane==0)malformed=0;GroupMemoryBarrierWithGroupSync();
            uint n=0;if(lane<chunks){n=scratch.Load(countAt()+(bin*chunks+lane)*4);uint cap=min(192,perBatch-lane*192);
                if(n>cap){InterlockedOr(malformed,1);n=0;}chunkCounts[lane]=n;}
            scan[lane]=n;GroupMemoryBarrierWithGroupSync();
            for(uint step=1;step<256;step<<=1){uint add=lane>=step?scan[lane-step]:0;GroupMemoryBarrierWithGroupSync();scan[lane]+=add;GroupMemoryBarrierWithGroupSync();}
            if(lane<chunks)chunkPrefix[lane]=scan[lane]-n;GroupMemoryBarrierWithGroupSync();
            // Validate every consumed slot ID before any fallback.Load2/reference write.
            for(uint local=lane;local<perBatch;local+=256){uint ch=local/192;uint rank=local%192;
                if(rank<chunkCounts[ch]){uint slot=scratch.Load((first+local)*4);uint low=first+ch*192;
                    if(slot<low||slot>=min(first+perBatch,low+192))InterlockedOr(malformed,2);}}
            GroupMemoryBarrierWithGroupSync();
            uint total=scan[255];bool bad=malformed!=0;bool full=bad||total>(bin==faultBatch?capacity:perBatch)||(bin==faultBatch&&saturated!=0);
            for(uint local=lane;local<perBatch;local+=256){
                if(full)refs.Store2((first+local)*8,fallback.Load2((first+local)*8));
                else {uint ch=local/192;uint rank=local%192;if(rank<chunkCounts[ch]){uint slot=scratch.Load((first+local)*4);refs.Store2((first+chunkPrefix[ch]+rank)*8,fallback.Load2(slot*8));}}
            }
            if(lane==0){uint selected=full?perBatch:total;uint4 result=uint4(bad||(bin==faultBatch&&saturated!=0)?0xffffffff:total,full?1:0,selected,selected!=0?1:0);
                scratch.Store4(active*4+bin*16,result);status.Store4(bin*16,result);uint geometry=32+active*96;
                args.Store4(bin*20,uint4(indices,selected,scene.Load(geometry+32),0));args.Store(bin*20+16,0);}
        }
        """;
}
