using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Versions;

internal static class Program
{
    private const string BinMagic = "MOR1";

    // 自动清理：剔除引擎内置、模板、其他平台与构建残留等用不上的内容（对应 .net / Android / 主机平台等）
    private const string DefaultExcludes =
        "/Engine/,.net,Android,Linux,IOS,Mac,PS4,PS5,Switch,XboxOne,Scarlett,Editor,StarterContent,Movies,Tutorial," +
        "Mannequin,FirstPerson,VirtualReality,Template,Debug,Test";

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: MorphDump <pakDir> <usmap> <outDir> <probe|dump> [limit] [filter] [game]");
            return 2;
        }

        var pakDir = Path.GetFullPath(args[0]);
        var usmap = Path.GetFullPath(args[1]);
        var outDir = Path.GetFullPath(args[2]);
        var mode = args[3].Trim().ToLowerInvariant();
        var limit = args.Length > 4 && int.TryParse(args[4], out var l) ? l : 0;
        var filter = args.Length > 5 ? args[5].Trim() : string.Empty;
        var game = EGame.GAME_UE5_1;
        if (args.Length > 6 && Enum.TryParse<EGame>(args[6], true, out var requested)) game = requested;

        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        void Say(string s)
        {
            Console.WriteLine(s);
            log.AppendLine(s);
        }

        Say($"[cfg] pakDir={pakDir} mode={mode} limit={limit} filter='{filter}' game={game}");

        var provider = new DefaultFileProvider(pakDir, SearchOption.TopDirectoryOnly, true, new VersionContainer(game));
        if (File.Exists(usmap))
        {
            provider.MappingsContainer = new FileUsmapTypeMappingsProvider(usmap);
            Say("[usmap] attached " + usmap);
        }
        else
        {
            Say("[usmap] NOT FOUND, using internal mappings");
        }

        provider.Initialize();
        try { provider.Mount(); } catch (Exception e) { Say("[mount] " + e.GetType().Name + ": " + e.Message); }
        Say("[files] total=" + provider.Files.Count);

        var excludeRaw = Environment.GetEnvironmentVariable("EXCLUDE_TOKENS") ?? DefaultExcludes;
        var excludes = excludeRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var keys = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
            .Where(k => !excludes.Any(x => k.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
        Say("[exclude] " + string.Join(",", excludes));
        if (filter.Length > 0)
            keys = keys.Where(k => k.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (limit > 0) keys = keys.Take(limit).ToList();
        Say("[keys] " + keys.Count);

        if (mode == "list")
        {
            File.WriteAllLines(Path.Combine(outDir, "keys.txt"), keys);
            Say("[list] wrote keys.txt lines=" + keys.Count);
            return 0;
        }

        var dataDir = Path.Combine(outDir, "data");
        Directory.CreateDirectory(dataDir);

        long meshesSeen = 0, meshesWithMorph = 0, meshesWithData = 0;
        long morphTotal = 0, morphWithData = 0, morphEmpty = 0, lodTotal = 0, deltaTotal = 0, err = 0;
        long overflow = 0;
        long baseBytes = 0, deltaBytes = 0;
        long estBaseVerts = 0, estDeltas = 0;
        var index = new List<object>();
        var probeLines = new List<string>();

        foreach (var key in keys)
        {
            try
            {
                var package = provider.LoadPackage(key);
                var exportsAll = package.GetExports();
                var meshExports = new List<USkeletalMesh>();
                var allMorphs = new List<UMorphTarget>();
                foreach (var ex0 in exportsAll)
                {
                    if (ex0 is USkeletalMesh sm0) meshExports.Add(sm0);
                    else if (ex0 is UMorphTarget mu0) allMorphs.Add(mu0);
                }
                var packAssign = new List<UMorphTarget>[meshExports.Count];
                var packBufLen = new int[meshExports.Count];
                for (var mi0 = 0; mi0 < meshExports.Count; mi0++)
                {
                    packAssign[mi0] = new List<UMorphTarget>();
                    var lc0 = meshExports[mi0].LODModels?.Length ?? 0;
                    for (var li0 = 0; li0 < lc0; li0++)
                    {
                        var bl = meshExports[mi0].LODModels?[li0]?.MorphTargetVertexInfoBuffers?.BatchesPerMorph?.Length ?? 0;
                        if (bl > packBufLen[mi0]) packBufLen[mi0] = bl;
                    }
                }
                var orphan = new List<UMorphTarget>();
                foreach (var am in allMorphs)
                {
                    var nbv = 0;
                    try { var pl = am.MorphLODModels; if (pl != null && pl.Length > 0) nbv = pl[0]?.NumBaseMeshVerts ?? 0; } catch { }
                    var hits = new List<int>();
                    for (var i0 = 0; i0 < meshExports.Count; i0++)
                    {
                        var lv0 = meshExports[i0].LODModels?.Select(x => x?.NumVertices ?? 0).ToArray() ?? Array.Empty<int>();
                        if (nbv > 0 && Array.IndexOf(lv0, nbv) >= 0) hits.Add(i0);
                    }
                    if (hits.Count == 1) packAssign[hits[0]].Add(am);
                    else if (meshExports.Count == 1) packAssign[0].Add(am);
                    else orphan.Add(am);
                }
                for (var i0 = 0; i0 < meshExports.Count && orphan.Count > 0; i0++)
                {
                    if (packAssign[i0].Count > 0 || packBufLen[i0] <= 0) continue;
                    if (packBufLen[i0] != orphan.Count) continue;
                    packAssign[i0].AddRange(orphan);
                    orphan.Clear();
                }
                if (orphan.Count > 0)
                {
                    var bufSum = packBufLen.Sum();
                    if (meshExports.Count == 1 || bufSum == orphan.Count)
                    {
                        // cooked 剥离引用后按原始顺序切分：各网格缓冲槽位数即其 morph 数量
                        var off = 0;
                        for (var i2 = 0; i2 < meshExports.Count; i2++)
                        {
                            var take = packBufLen[i2];
                            for (var k2 = 0; k2 < take && off < orphan.Count; k2++) packAssign[i2].Add(orphan[off++]);
                        }
                        orphan.Clear();
                    }
                }
                if (orphan.Count > 0 && mode != "dump")
                    Say("[orphan] " + key + " n=" + orphan.Count + " bufLen=" + string.Join("/", packBufLen) + " names=" + string.Join(",", orphan.Select(x => x.Name).Take(20)));

                for (var meshIdx = 0; meshIdx < meshExports.Count; meshIdx++)
                {
                    var mesh = meshExports[meshIdx];
                    meshesSeen++;

                    var lodVertexCountsRaw = mesh.LODModels?.Select(x => x?.NumVertices ?? 0).ToArray() ?? Array.Empty<int>();

                    var morphList = new List<UMorphTarget>();
                    var morphIdxList = new List<int>();
                    if (mesh.MorphTargets != null)
                    {
                        for (var mi0 = 0; mi0 < mesh.MorphTargets.Length; mi0++)
                        {
                            try
                            {
                                if (mesh.MorphTargets[mi0] != null && mesh.MorphTargets[mi0].TryLoad<UMorphTarget>(out var mt) && mt != null)
                                {
                                    morphList.Add(mt);
                                    morphIdxList.Add(mi0);
                                }
                            }
                            catch { }
                        }
                    }
                    foreach (var am in packAssign[meshIdx])
                    {
                        if (morphList.Any(x => string.Equals(x.Name, am.Name, StringComparison.Ordinal))) continue;
                        morphList.Add(am);
                        morphIdxList.Add(-1);
                    }
                    for (var k = 0; k < morphIdxList.Count; k++) if (morphIdxList[k] < 0) morphIdxList[k] = k;

                    var morphCount = morphList.Count;
                    if (morphCount == 0) continue;
                    meshesWithMorph++;
                    Say("[morphsrc] " + key + " inline=" + (mesh.MorphTargets?.Length ?? 0) + " exports=" + morphList.Count + " bufLen=" + packBufLen[meshIdx] + " lodVerts=" + string.Join("/", lodVertexCountsRaw));

                    try { mesh.PopulateMorphTargetVerticesData(); }
                    catch (Exception e) { Say("[pop-err] " + key + " -> " + e.GetType().Name + ": " + e.Message); }

                    var lodCount = mesh.LODModels?.Length ?? 0;
                    var lodVertCounts = new int[lodCount];
                    for (var i = 0; i < lodCount; i++) lodVertCounts[i] = mesh.LODModels?[i]?.NumVertices ?? 0;

                    if (mode != "dump")
                    {
                        var bufInfo = new List<string>();
                        for (var i = 0; i < lodCount; i++)
                        {
                            var b0 = mesh.LODModels?[i]?.MorphTargetVertexInfoBuffers;
                            bufInfo.Add("l" + i + "=" + (b0 == null ? "null" : ("batches" + (b0.BatchesPerMorph?.Length ?? 0) + "/t" + b0.NumTotalBatches)));
                        }
                        Say("[vbuf] " + key + " lodModels=" + lodCount + " morphTargets=" + (mesh.MorphTargets?.Length ?? -1) + " " + string.Join(" ", bufInfo));
                    }

                    var slug = Slug(key);
                    var meshEntry = new Dictionary<string, object>
                    {
                        ["path"] = key,
                        ["slug"] = slug,
                        ["lodVertexCounts"] = lodVertCounts,
                        ["morphCount"] = morphCount
                    };

                    var baseMeta = new List<object>();
                    if (mode == "dump" && lodCount > 0)
                    {
                        var v0 = mesh.LODModels![0]?.VertexBufferGPUSkin?.VertsFloat;
                        var n0 = v0?.Length ?? 0;
                        if (n0 > 0)
                        {
                            var buf = new byte[4 + n0 * 12];
                            BitConverter.GetBytes(n0).CopyTo(buf, 0);
                            var off = 4;
                            for (var i = 0; i < n0; i++)
                            {
                                var p = v0![i].Pos;
                                BitConverter.GetBytes((float)p.X).CopyTo(buf, off); off += 4;
                                BitConverter.GetBytes((float)p.Y).CopyTo(buf, off); off += 4;
                                BitConverter.GetBytes((float)p.Z).CopyTo(buf, off); off += 4;
                            }
                            var name = slug + "_base_lod0.bin";
                            File.WriteAllBytes(Path.Combine(dataDir, name), buf);
                            baseBytes += buf.Length;
                            baseMeta.Add(new Dictionary<string, object> { ["lod"] = 0, ["count"] = n0, ["file"] = name });
                        }
                    }
                    meshEntry["base"] = baseMeta;
                    if (lodCount > 0) estBaseVerts += lodVertCounts[0];

                    var morphsMeta = new List<object>();
                    var meshHasData = false;

                    for (var mi = 0; mi < morphCount; mi++)
                    {
                        morphTotal++;
                        string morphName;
                        try { morphName = morphList[mi]?.Name ?? ("morph_" + mi); }
                        catch { morphName = "morph_" + mi; }
                        if (string.IsNullOrEmpty(morphName)) morphName = "morph_" + mi;

                        var morphMeta = new Dictionary<string, object>
                        {
                            ["index"] = mi,
                            ["name"] = morphName
                        };
                        var lodMeta = new List<object>();
                        var filesMeta = new List<object>();
                        var morphDeltaCount = 0;

                        if (true)
                        {
                            var morph = morphList[mi];
                            var plainLods = morph.MorphLODModels ?? Array.Empty<FMorphTargetLODModel>();
                            var lodAccum = new List<FMorphTargetLODModel>();

                            // 优先从 LOD 顶点缓冲还原：cooked 构建已剥离 CPU morph 原始数据
                            var morphIndex = mi < morphIdxList.Count ? morphIdxList[mi] : -1;
                            var secIdx = Array.Empty<int>();
                            try
                            {
                                if (plainLods.Length > 0 && plainLods[0]?.SectionIndices != null) secIdx = plainLods[0].SectionIndices;
                            }
                            catch { }
                            if (morphIndex >= 0)
                            {
                                for (var li = 0; li < lodCount; li++)
                                {
                                    var vb = mesh.LODModels?[li]?.MorphTargetVertexInfoBuffers;
                                    if (vb == null) break;
                                    if (vb.BatchesPerMorph == null || morphIndex >= vb.BatchesPerMorph.Length) continue;
                                    if (vb.BatchesPerMorph[morphIndex] == 0) continue;
                                    try
                                    {
                                        lodAccum.Add(new FMorphTargetLODModel(vb, morphIndex, secIdx));
                                    }
                                    catch (Exception ve)
                                    {
                                        if (probeLines.Count < 400) probeLines.Add("[vb-err] " + key + " m" + mi + " l" + li + " " + ve.GetType().Name + ": " + ve.Message);
                                    }
                                }
                            }

                            for (var li = 0; li < 8 && lodAccum.Count == 0; li++)
                            {
                                if (morph.TryGetCompressedLODModel(li, out var cm))
                                {
                                    try
                                    {
                                        lodAccum.Add(new FMorphTargetLODModel(Array.Empty<int>(), cm.PackedDeltaHeaders,
                                            cm.PackedDeltaData, cm.PositionPrecision, cm.TangentPrecision));
                                    }
                                    catch (Exception ce)
                                    {
                                        if (probeLines.Count < 400) probeLines.Add("[cm-err] " + key + " m" + mi + " l" + li + " " + ce.GetType().Name + ": " + ce.Message);
                                    }
                                }
                                else if (li < plainLods.Length)
                                {
                                    lodAccum.Add(plainLods[li]);
                                }
                                else
                                {
                                    break;
                                }
                            }
                            if (lodAccum.Count == 0 && plainLods.Length > 0) lodAccum.AddRange(plainLods);
                            var lods = lodAccum.ToArray();
                            if (probeLines.Count < 400 && mode != "dump")
                                probeLines.Add($"[probe] {key} morph#{mi} '{morphName}' lods={lods.Length} " +
                                               string.Join(",", lods.Select(x => x?.Vertices?.Length ?? 0)));

                            for (var li = 0; li < lods.Length; li++)
                            {
                                var lodModel = lods[li];
                                var verts = lodModel?.Vertices ?? Array.Empty<FMorphTargetDelta>();
                                lodTotal++;
                                var count = verts.Length;
                                morphDeltaCount += count;
                                deltaTotal += count;
                                estDeltas += count;
                                lodMeta.Add(new Dictionary<string, object>
                                {
                                    ["lod"] = li,
                                    ["count"] = count,
                                    ["numBaseMeshVerts"] = lodModel?.NumBaseMeshVerts ?? 0
                                });

                                if (count > 0) meshHasData = true;

                                var maxIdx = -1L;
                                for (var vi = 0; vi < count; vi++)
                                {
                                    var si = (long)verts[vi].SourceIdx;
                                    if (si > maxIdx) maxIdx = si;
                                }
                                var meshVerts = li < lodVertexCountsRaw.Length ? lodVertexCountsRaw[li] : 0;
                                if (count > 0 && (maxIdx >= meshVerts || maxIdx < 0))
                                    overflow++;
                                if (mode != "dump" && probeLines.Count < 400 && li == 0)
                                    probeLines.Add("[chk] " + key + " m" + mi + " '" + morphName + "' maxIdx=" + maxIdx + " meshVerts=" + meshVerts + " n=" + count);

                                if (mode == "dump")
                                {
                                    var fname = $"{slug}_m{mi}_l{li}.bin";
                                    using (var fs = new FileStream(Path.Combine(dataDir, fname), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                                    {
                                        var head = new byte[8];
                                        Encoding.ASCII.GetBytes(BinMagic).CopyTo(head, 0);
                                        BitConverter.GetBytes(count).CopyTo(head, 4);
                                        fs.Write(head, 0, 8);
                                        var rec = new byte[28];
                                        for (var vi = 0; vi < count; vi++)
                                        {
                                            var d = verts[vi];
                                            BitConverter.GetBytes(d.SourceIdx).CopyTo(rec, 0);
                                            BitConverter.GetBytes((float)d.PositionDelta.X).CopyTo(rec, 4);
                                            BitConverter.GetBytes((float)d.PositionDelta.Y).CopyTo(rec, 8);
                                            BitConverter.GetBytes((float)d.PositionDelta.Z).CopyTo(rec, 12);
                                            BitConverter.GetBytes((float)d.TangentZDelta.X).CopyTo(rec, 16);
                                            BitConverter.GetBytes((float)d.TangentZDelta.Y).CopyTo(rec, 20);
                                            BitConverter.GetBytes((float)d.TangentZDelta.Z).CopyTo(rec, 24);
                                            fs.Write(rec, 0, 28);
                                        }
                                    }
                                    deltaBytes += 8 + (long)count * 28;
                                    filesMeta.Add(new Dictionary<string, object> { ["lod"] = li, ["count"] = count, ["file"] = fname });
                                }
                            }
                        }
                        else
                        {
                            if (probeLines.Count < 400)
                                probeLines.Add($"[probe-load-fail] {key} morph#{mi} '{morphName}'");
                        }

                        if (morphDeltaCount > 0) morphWithData++; else morphEmpty++;
                        morphMeta["deltas"] = morphDeltaCount;
                        morphMeta["lods"] = lodMeta;
                        morphMeta["files"] = filesMeta;
                        morphsMeta.Add(morphMeta);
                    }

                    if (meshHasData) meshesWithData++;
                    meshEntry["morphs"] = morphsMeta;

                    if (mode == "dump")
                    {
                        File.WriteAllText(Path.Combine(dataDir, slug + ".json"),
                            Newtonsoft.Json.JsonConvert.SerializeObject(meshEntry, Newtonsoft.Json.Formatting.None));
                    }
                    index.Add(meshEntry);
                    Say($"[mesh] {key} lods={lodCount} morphs={morphCount} slug={slug}");
                }
            }
            catch (Exception e)
            {
                err++;
                if (err <= 20) Say("[error] " + key + " -> " + e.GetType().Name + ": " + e.Message);
            }
        }

        Say($"[counts] meshes={meshesSeen} withMorph={meshesWithMorph} withData={meshesWithData} morphs={morphTotal} morphWithData={morphWithData} morphEmpty={morphEmpty} lodEntries={lodTotal} deltas={deltaTotal} overflow={overflow} err={err}");
        Say($"[bytes] base={baseBytes} deltas={deltaBytes}");
        Say($"[est] baseVerts={estBaseVerts} estBaseBytes={estBaseVerts * 12} estDeltaBytes={estDeltas * 28} estTotalMB={(estBaseVerts * 12 + estDeltas * 28) / 1048576}");
        foreach (var line in probeLines) Say(line);

        var summary = new Dictionary<string, object>
        {
            ["generatedAt"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["mode"] = mode,
            ["filter"] = filter,
            ["game"] = game.ToString(),
            ["counts"] = new Dictionary<string, object>
            {
                ["meshes"] = meshesSeen,
                ["meshesWithMorph"] = meshesWithMorph,
                ["meshesWithData"] = meshesWithData,
                ["morphs"] = morphTotal,
                ["morphsWithData"] = morphWithData,
                ["morphsEmpty"] = morphEmpty,
                ["lodEntries"] = lodTotal,
                ["deltas"] = deltaTotal,
                ["errors"] = err
            },
            ["meshes"] = index
        };
        File.WriteAllText(Path.Combine(outDir, "morph_index.json"),
            Newtonsoft.Json.JsonConvert.SerializeObject(summary, Newtonsoft.Json.Formatting.None));
        File.WriteAllText(Path.Combine(outDir, "run.log"), log.ToString());

        return deltaTotal > 0 ? 0 : 5;
    }

    private static string Slug(string key)
    {
        var s = key.Replace("\\", "/");
        var last = s.Split('/').Last();
        if (last.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) last = last[..^7];
        var sb = new StringBuilder();
        foreach (var ch in last)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' ? ch : '_');
        if (sb.Length > 80) sb.Length = 80;
        var hash = (uint)key.GetHashCode() % 100000u;
        return sb.ToString() + "_" + hash.ToString("D5");
    }
}
