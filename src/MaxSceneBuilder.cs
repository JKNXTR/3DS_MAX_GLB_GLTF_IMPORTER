using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Max;
using ManagedServices;

namespace JK_glTF_Importer
{
    public class MaxSceneBuilder
    {
        private readonly GltfDocument _doc;
        private readonly ImportOptions _opts;
        private readonly IGlobal _global;
        private readonly IInterface _ip;

        private float _unitScale = 1.0f;
        private string _textureOutputDir;

        // Maps glTF indices -> 3ds Max objects
        private readonly Dictionary<int, string> _extractedImagePaths = new Dictionary<int, string>();
        private readonly Dictionary<string, string> _extractedChannelPaths = new Dictionary<string, string>();
        private readonly Dictionary<int, string> _createdMaterialVars = new Dictionary<int, string>();
        private readonly Dictionary<int, ITriObject> _sharedMeshObjects = new Dictionary<int, ITriObject>();
        private readonly Dictionary<int, string> _meshMultiMaterialVars = new Dictionary<int, string>();
        private readonly Dictionary<int, IINode> _nodeMap = new Dictionary<int, IINode>();
        private readonly HashSet<int> _jointNodeIndices = new HashSet<int>();

        public MaxSceneBuilder(GltfDocument doc, ImportOptions opts)
        {
            _doc = doc;
            _opts = opts;
            _global = GlobalInterface.Instance;
            _ip = _global.COREInterface;
        }

        public void Build()
        {
            // 1. Compute Unit Scale (glTF is in meters)
            if (_opts.ScaleMode == UnitScaleMode.AutoFromSystemUnits)
            {
                try
                {
                    float metersToSys = QueryFloatMs("units.decodeValue \"1m\"");
                    _unitScale = metersToSys > 0f ? metersToSys : 1.0f;
                }
                catch
                {
                    _unitScale = 1.0f;
                }
            }
            else
            {
                _unitScale = _opts.ManualScaleFactor;
            }

            // 2. Prepare texture output directory
            PrepareTextureDirectory();

            // 3. Identify all joint nodes from skins
            if (_opts.ImportSkins)
            {
                foreach (var skin in _doc.Skins)
                {
                    foreach (int j in skin.Joints)
                        _jointNodeIndices.Add(j);
                    if (skin.Skeleton >= 0)
                        _jointNodeIndices.Add(skin.Skeleton);
                }
            }

            // 4. Import Materials
            if (_opts.ImportMaterials)
            {
                for (int i = 0; i < _doc.Materials.Count; i++)
                    _createdMaterialVars[i] = CreateMaxMaterial(i, _doc.Materials[i]);
            }

            // 5. Determine root nodes from active scene
            GltfSceneImport.TracePublic($"Build: nodes ({_doc.Nodes.Count})");
            List<int> rootNodes = new List<int>();
            if (_doc.Scenes.Count > 0)
            {
                int scIdx = (_doc.DefaultScene >= 0 && _doc.DefaultScene < _doc.Scenes.Count) ? _doc.DefaultScene : 0;
                rootNodes.AddRange(_doc.Scenes[scIdx].Nodes);
            }
            else if (_doc.Nodes.Count > 0)
            {
                // Fallback: find nodes without parents
                var hasParent = new HashSet<int>();
                foreach (var n in _doc.Nodes)
                    foreach (int c in n.Children)
                        hasParent.Add(c);
                for (int i = 0; i < _doc.Nodes.Count; i++)
                    if (!hasParent.Contains(i)) rootNodes.Add(i);
            }

            IINode sceneRootDummy = null;
            if (_opts.GroupByScene)
            {
                string scName = Path.GetFileNameWithoutExtension(_doc.FilePath) ?? "glTF_Scene";
                var dummyObj = _ip.CreateInstance(SClass_ID.Helper, _global.Class_ID.Create((uint)BuiltInClassIDA.DUMMY_CLASS_ID, 0)) as IObject;
                sceneRootDummy = CreateNode(dummyObj, scName);
            }

            // 6. Build Node Hierarchy
            foreach (int rootIdx in rootNodes)
                BuildNodeRecursive(rootIdx, sceneRootDummy);

            // 7. Apply Skins (Bone weights)
            if (_opts.ImportSkins)
                ApplySkins();

            // 8. Apply Morph Targets
            if (_opts.ImportMorphTargets && _opts.ImportMeshes)
                ApplyMorphTargets();

            // 9. Apply Animations
            if (_opts.ImportAnimations && _doc.Animations.Count > 0)
                ApplyAnimations();

            // 10. Refresh viewports
            _ip.RedrawViews(_ip.Time, RedrawFlags.Normal, null);
        }

        private void PrepareTextureDirectory()
        {
            if (!_opts.ExtractEmbeddedTextures) return;

            string baseName = Path.GetFileNameWithoutExtension(_doc.FilePath) ?? "gltf";
            if (_opts.TextureMode == TextureExtractMode.TempFolder)
            {
                _textureOutputDir = Path.Combine(Path.GetTempPath(), "JK_glTF_Importer", baseName + "_textures");
            }
            else if (_opts.TextureMode == TextureExtractMode.CustomFolder && !string.IsNullOrEmpty(_opts.CustomTextureFolder))
            {
                _textureOutputDir = _opts.CustomTextureFolder;
            }
            else
            {
                _textureOutputDir = Path.Combine(_doc.BaseDirectory, baseName + "_textures");
            }
        }

        private string ResolveTextureFile(int textureIndex)
        {
            if (textureIndex < 0 || textureIndex >= _doc.Textures.Count) return null;
            int imgIdx = _doc.Textures[textureIndex].Source;
            if (imgIdx < 0 || imgIdx >= _doc.Images.Count) return null;

            if (_extractedImagePaths.TryGetValue(imgIdx, out string cached))
                return cached;

            var img = _doc.Images[imgIdx];
            // If external non-data URI exists on disk and we don't need extraction
            if (!string.IsNullOrEmpty(img.Uri) && !img.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                string externalPath = Path.Combine(_doc.BaseDirectory, Uri.UnescapeDataString(img.Uri));
                if (File.Exists(externalPath))
                {
                    _extractedImagePaths[imgIdx] = externalPath;
                    return externalPath;
                }
            }

            if (!_opts.ExtractEmbeddedTextures) return null;

            byte[] bytes = _doc.GetImageBytes(imgIdx, out string ext);
            if (bytes == null || bytes.Length == 0) return null;

            if (!Directory.Exists(_textureOutputDir))
                Directory.CreateDirectory(_textureOutputDir);

            string safeName = SanitizeFileName(string.IsNullOrEmpty(img.Name) ? $"tex_{imgIdx}" : img.Name);
            string outPath = Path.Combine(_textureOutputDir, $"{safeName}_{imgIdx}{ext}");
            File.WriteAllBytes(outPath, bytes);
            _extractedImagePaths[imgIdx] = outPath;
            return outPath;
        }

        #region Coordinate & Transform Helpers

        private IPoint3 ConvertPoint(float x, float y, float z)
        {
            if (_opts.ConvertYUpToZUp)
                return _global.Point3.Create(x * _unitScale, -z * _unitScale, y * _unitScale);
            return _global.Point3.Create(x * _unitScale, y * _unitScale, z * _unitScale);
        }

        private IPoint3 ConvertDirection(float x, float y, float z)
        {
            if (_opts.ConvertYUpToZUp)
                return _global.Point3.Create(x, -z, y);
            return _global.Point3.Create(x, y, z);
        }

        private IMatrix3 GetNodeLocalMatrix(GltfNode node)
        {
            float tx = 0, ty = 0, tz = 0;
            float qx = 0, qy = 0, qz = 0, qw = 1;
            float sx = 1, sy = 1, sz = 1;

            if (node.Matrix != null && node.Matrix.Length == 16)
            {
                DecomposeColumnMajorMat4(node.Matrix, out tx, out ty, out tz, out qx, out qy, out qz, out qw, out sx, out sy, out sz);
            }
            else
            {
                if (node.Translation != null && node.Translation.Length >= 3)
                {
                    tx = node.Translation[0]; ty = node.Translation[1]; tz = node.Translation[2];
                }
                if (node.Rotation != null && node.Rotation.Length >= 4)
                {
                    qx = node.Rotation[0]; qy = node.Rotation[1]; qz = node.Rotation[2]; qw = node.Rotation[3];
                }
                if (node.Scale != null && node.Scale.Length >= 3)
                {
                    sx = node.Scale[0]; sy = node.Scale[1]; sz = node.Scale[2];
                }
            }

            if (_opts.ConvertYUpToZUp)
            {
                (ty, tz) = (-tz, ty);
                (qy, qz) = (-qz, qy);
                (sy, sz) = (sz, sy);
            }

            tx *= _unitScale;
            ty *= _unitScale;
            tz *= _unitScale;

            // Build Max Matrix3: Scale * Rotation + Translation
            var mat = _global.Matrix3.Create(true);
            // Note: Autodesk.Max.IQuat uses (x, y, z, w); SetRotate takes IQuat
            // In 3ds Max, Quat.MakeMatrix / SetRotate uses opposite handedness convention for Quat -> Matrix3
            // Specifically, Max's Quat(x,y,z,w) rotates opposite to standard right-handed quaternion unless negated (-x,-y,-z,w)
            var quat = _global.Quat.Create(-qx, -qy, -qz, qw);
            quat.Normalize();
            mat.SetRotate(quat);
            mat.PreScale(_global.Point3.Create(sx, sy, sz));
            mat.SetTranslate(_global.Point3.Create(tx, ty, tz));
            return mat;
        }

        private static void DecomposeColumnMajorMat4(
            float[] m,
            out float tx, out float ty, out float tz,
            out float qx, out float qy, out float qz, out float qw,
            out float sx, out float sy, out float sz)
        {
            tx = m[12]; ty = m[13]; tz = m[14];

            float c0x = m[0], c0y = m[1], c0z = m[2];
            float c1x = m[4], c1y = m[5], c1z = m[6];
            float c2x = m[8], c2y = m[9], c2z = m[10];

            sx = (float)Math.Sqrt(c0x * c0x + c0y * c0y + c0z * c0z);
            sy = (float)Math.Sqrt(c1x * c1x + c1y * c1y + c1z * c1z);
            sz = (float)Math.Sqrt(c2x * c2x + c2y * c2y + c2z * c2z);

            if (sx < 1e-6f) sx = 1f;
            if (sy < 1e-6f) sy = 1f;
            if (sz < 1e-6f) sz = 1f;

            float r00 = c0x / sx, r10 = c0y / sx, r20 = c0z / sx;
            float r01 = c1x / sy, r11 = c1y / sy, r21 = c1z / sy;
            float r02 = c2x / sz, r12 = c2y / sz, r22 = c2z / sz;

            // Check negative determinant (reflection)
            float det = r00 * (r11 * r22 - r12 * r21) - r01 * (r10 * r22 - r12 * r20) + r02 * (r10 * r21 - r11 * r20);
            if (det < 0f)
            {
                sx = -sx;
                r00 = -r00; r10 = -r10; r20 = -r20;
            }

            float trace = r00 + r11 + r22;
            if (trace > 0f)
            {
                float s = (float)Math.Sqrt(trace + 1f) * 2f;
                qw = 0.25f * s;
                qx = (r21 - r12) / s;
                qy = (r02 - r20) / s;
                qz = (r10 - r01) / s;
            }
            else if (r00 > r11 && r00 > r22)
            {
                float s = (float)Math.Sqrt(1f + r00 - r11 - r22) * 2f;
                qw = (r21 - r12) / s;
                qx = 0.25f * s;
                qy = (r01 + r10) / s;
                qz = (r02 + r20) / s;
            }
            else if (r11 > r22)
            {
                float s = (float)Math.Sqrt(1f + r11 - r00 - r22) * 2f;
                qw = (r02 - r20) / s;
                qx = (r01 + r10) / s;
                qy = 0.25f * s;
                qz = (r12 + r21) / s;
            }
            else
            {
                float s = (float)Math.Sqrt(1f + r22 - r00 - r11) * 2f;
                qw = (r10 - r01) / s;
                qx = (r02 + r20) / s;
                qy = (r12 + r21) / s;
                qz = 0.25f * s;
            }
        }

        #endregion

        #region Node & Geometry Building

        private void BuildNodeRecursive(int nodeIdx, IINode parentMaxNode)
        {
            if (nodeIdx < 0 || nodeIdx >= _doc.Nodes.Count) return;
            var gNode = _doc.Nodes[nodeIdx];
            string nodeName = string.IsNullOrEmpty(gNode.Name) ? $"Node_{nodeIdx}" : gNode.Name;

            IINode maxNode = null;

            if (gNode.Mesh >= 0 && _opts.ImportMeshes && gNode.Mesh < _doc.Meshes.Count)
            {
                ITriObject triObj = GetOrCreateMeshObject(gNode.Mesh, out string meshMtlVar);
                if (triObj != null)
                {
                    maxNode = CreateNode(triObj, nodeName);
                    if (!string.IsNullOrEmpty(meshMtlVar))
                        ExecMs($"try((maxOps.getNodeByHandle {maxNode.Handle}).material = {meshMtlVar})catch()");
                    if (_opts.WeldVertices)
                        ExecMs($"try(meshop.weldVertsByThreshold (maxOps.getNodeByHandle {maxNode.Handle}) #all {F(0.0001f * _unitScale)})catch()");
                }
            }
            else if (gNode.Camera >= 0 && _opts.ImportCameras && gNode.Camera < _doc.Cameras.Count)
            {
                maxNode = CreateCameraNode(gNode.Camera, nodeName);
            }
            else if (gNode.Light >= 0 && _opts.ImportLights && gNode.Light < _doc.Lights.Count)
            {
                maxNode = CreateLightNode(gNode.Light, nodeName);
            }

            if (maxNode == null)
            {
                // Joint / Bone or Empty Hierarchy node
                if (_jointNodeIndices.Contains(nodeIdx) && _opts.BoneStyle == BoneStyleMode.BlenderLike)
                {
                    // Create a Bone/Point helper with cross/box for clean viewport visualization
                    var ptObj = _ip.CreateInstance(SClass_ID.Helper, _global.Class_ID.Create((uint)BuiltInClassIDA.POINTHELP_CLASS_ID, 0)) as IObject;
                    maxNode = CreateNode(ptObj, nodeName);
                    float sz = _opts.BoneDisplaySize * _unitScale;
                    uint handle = maxNode.Handle;
                    ExecMs($"try((maxOps.getNodeByHandle {handle}).size = {F(sz)}; (maxOps.getNodeByHandle {handle}).Box = true; (maxOps.getNodeByHandle {handle}).cross = true; (maxOps.getNodeByHandle {handle}).showLinks = true)catch()");
                }
                else
                {
                    var dummyObj = _ip.CreateInstance(SClass_ID.Helper, _global.Class_ID.Create((uint)BuiltInClassIDA.DUMMY_CLASS_ID, 0)) as IObject;
                    maxNode = CreateNode(dummyObj, nodeName);
                }
            }

            _nodeMap[nodeIdx] = maxNode;

            if (parentMaxNode != null)
                parentMaxNode.AttachChild(maxNode, false);

            // Compute world transform from parent * local
            IMatrix3 localMat = GetNodeLocalMatrix(gNode);
            if (gNode.Camera >= 0 || gNode.Light >= 0)
            {
                // glTF camera/light looks down -Z, Max looks down -Z (Z-up: +90 deg X maps -Z to +Y)
                var rotX90 = _global.Matrix3.Create(true);
                rotX90.RotateX((float)(Math.PI * 0.5));
                localMat = rotX90.Multiply(localMat);
            }

            IMatrix3 worldMat = parentMaxNode != null
                ? localMat.Multiply(parentMaxNode.GetNodeTM(0, _global.Interval.Create()))
                : localMat;

            maxNode.SetNodeTM(0, worldMat);

            // Extras -> User Defined Properties
            if (_opts.ImportExtrasAsUserProps && gNode.Extras != null && gNode.Extras.Count > 0)
            {
                var ser = new JavaScriptSerializer();
                foreach (var kv in gNode.Extras)
                {
                    string valStr = kv.Value is string s ? s : ser.Serialize(kv.Value);
                    maxNode.SetUserPropString(kv.Key, valStr);
                }
            }

            // EXT_mesh_gpu_instancing
            if (_opts.ImportGpuInstancing && gNode.Mesh >= 0 && gNode.GpuInstanceAttributes != null)
            {
                CreateGpuInstances(gNode, maxNode, worldMat);
            }

            // Recurse children
            foreach (int childIdx in gNode.Children)
                BuildNodeRecursive(childIdx, maxNode);
        }

        private void CreateGpuInstances(GltfNode gNode, IINode templateNode, IMatrix3 baseWorldMat)
        {
            if (!_opts.ImportMeshes || gNode.Mesh < 0 || gNode.Mesh >= _doc.Meshes.Count) return;
            var attrs = gNode.GpuInstanceAttributes;

            Vec3[] trans = attrs.TryGetValue("TRANSLATION", out int tAcc) ? _doc.ReadVec3(tAcc) : null;
            Vec4[] rots = attrs.TryGetValue("ROTATION", out int rAcc) ? _doc.ReadVec4(rAcc) : null;
            Vec3[] scales = attrs.TryGetValue("SCALE", out int sAcc) ? _doc.ReadVec3(sAcc) : null;

            int count = trans?.Length ?? rots?.Length ?? scales?.Length ?? 0;
            if (count <= 0) return;

            ITriObject triObj = GetOrCreateMeshObject(gNode.Mesh, out string meshMtlVar);
            if (triObj == null) return;

            for (int i = 0; i < count; i++)
            {
                float tx = trans != null && i < trans.Length ? trans[i].X : 0f;
                float ty = trans != null && i < trans.Length ? trans[i].Y : 0f;
                float tz = trans != null && i < trans.Length ? trans[i].Z : 0f;

                float qx = rots != null && i < rots.Length ? rots[i].X : 0f;
                float qy = rots != null && i < rots.Length ? rots[i].Y : 0f;
                float qz = rots != null && i < rots.Length ? rots[i].Z : 0f;
                float qw = rots != null && i < rots.Length ? rots[i].W : 1f;

                float sx = scales != null && i < scales.Length ? scales[i].X : 1f;
                float sy = scales != null && i < scales.Length ? scales[i].Y : 1f;
                float sz = scales != null && i < scales.Length ? scales[i].Z : 1f;

                if (_opts.ConvertYUpToZUp)
                {
                    (ty, tz) = (-tz, ty);
                    (qy, qz) = (-qz, qy);
                    (sy, sz) = (sz, sy);
                }

                var instMat = _global.Matrix3.Create(true);
                var q = _global.Quat.Create(-qx, -qy, -qz, qw);
                q.Normalize();
                instMat.SetRotate(q);
                instMat.PreScale(_global.Point3.Create(sx, sy, sz));
                instMat.SetTranslate(_global.Point3.Create(tx * _unitScale, ty * _unitScale, tz * _unitScale));

                var instNode = CreateNode(triObj, $"{templateNode.Name}_Inst_{i}");
                if (!string.IsNullOrEmpty(meshMtlVar))
                    ExecMs($"try((maxOps.getNodeByHandle {instNode.Handle}).material = {meshMtlVar})catch()");
                instNode.SetNodeTM(0, instMat.Multiply(baseWorldMat));
            }
        }

        private ITriObject GetOrCreateMeshObject(int meshIdx, out string assignedMaterialVar)
        {
            assignedMaterialVar = null;
            if (_opts.InstanceSharedMeshes && _sharedMeshObjects.TryGetValue(meshIdx, out var cachedTri))
            {
                _meshMultiMaterialVars.TryGetValue(meshIdx, out assignedMaterialVar);
                return cachedTri;
            }

            var gMesh = _doc.Meshes[meshIdx];
            if (gMesh.Primitives.Count == 0) return null;

            var triObj = _ip.CreateInstance(SClass_ID.Geomobject, _global.Class_ID.Create((uint)BuiltInClassIDA.TRIOBJ_CLASS_ID, 0)) as ITriObject;
            if (triObj == null) return null;

            IMesh maxMesh = triObj.Mesh;

            // Count total vertices and faces across all triangle primitives
            var primVertOffsets = new List<int>();
            var primPositions = new List<Vec3[]>();
            var primNormals = new List<Vec3[]>();
            var primIndices = new List<int[]>();
            var primUVs = new List<Dictionary<int, Vec2[]>>();
            var primColors = new List<Vec4[]>();
            var primMatSlots = new List<int>();
            var usedMaterialIds = new List<int>();

            int totalVerts = 0;
            int totalFaces = 0;
            int maxUvChannel = 0;
            bool anyHasColor = false;
            bool anyHasNormals = false;

            foreach (var prim in gMesh.Primitives)
            {
                if (prim.HasDraco) continue; // Cannot decode Draco without native lib
                if (prim.Mode != 4) continue; // Only TRIANGLES (mode 4)
                if (!prim.Attributes.TryGetValue("POSITION", out int posAcc)) continue;

                Vec3[] pos = _doc.ReadVec3(posAcc);
                if (pos.Length == 0) continue;

                int[] idx = prim.Indices >= 0 ? _doc.ReadScalarInt(prim.Indices) : BuildSequentialIndices(pos.Length);
                if (idx.Length < 3) continue;

                Vec3[] norm = null;
                if (_opts.ImportNormals && prim.Attributes.TryGetValue("NORMAL", out int normAcc))
                {
                    norm = _doc.ReadVec3(normAcc);
                    if (norm.Length == pos.Length) anyHasNormals = true;
                    else norm = null;
                }

                var uvs = new Dictionary<int, Vec2[]>();
                if (_opts.ImportAllUVs)
                {
                    foreach (var kv in prim.Attributes)
                    {
                        if (kv.Key.StartsWith("TEXCOORD_"))
                        {
                            if (int.TryParse(kv.Key.Substring(9), out int uvIdx))
                            {
                                int maxCh = uvIdx + 1;
                                if (maxCh > maxUvChannel) maxUvChannel = maxCh;
                                uvs[maxCh] = _doc.ReadVec2(kv.Value);
                            }
                        }
                    }
                }
                else if (prim.Attributes.TryGetValue("TEXCOORD_0", out int uv0Acc))
                {
                    maxUvChannel = Math.Max(maxUvChannel, 1);
                    uvs[1] = _doc.ReadVec2(uv0Acc);
                }

                Vec4[] colors = null;
                if (_opts.ImportVertexColors && prim.Attributes.TryGetValue("COLOR_0", out int colAcc))
                {
                    colors = _doc.ReadVec4(colAcc, 1f);
                    if (colors.Length == pos.Length) anyHasColor = true;
                    else colors = null;
                }

                primVertOffsets.Add(totalVerts);
                primPositions.Add(pos);
                primNormals.Add(norm);
                primIndices.Add(idx);
                primUVs.Add(uvs);
                primColors.Add(colors);

                int matSlot = usedMaterialIds.IndexOf(prim.Material);
                if (matSlot < 0)
                {
                    matSlot = usedMaterialIds.Count;
                    usedMaterialIds.Add(prim.Material);
                }
                primMatSlots.Add(matSlot);

                totalVerts += pos.Length;
                totalFaces += idx.Length / 3;
            }

            if (totalVerts == 0 || totalFaces == 0) return null;

            maxMesh.SetNumVerts(totalVerts, false, true);
            maxMesh.SetNumFaces(totalFaces, false, true);

            // Populate vertices
            int vCursor = 0;
            for (int p = 0; p < primPositions.Count; p++)
            {
                var pos = primPositions[p];
                for (int i = 0; i < pos.Length; i++)
                {
                    maxMesh.SetVert(vCursor++, ConvertPoint(pos[i].X, pos[i].Y, pos[i].Z));
                }
            }

            // Populate faces (supports both 3ds Max 2022 IMesh.Faces and 2023/2024+ IMesh.GetFace)
            var facesProp = typeof(IMesh).GetProperty("Faces");
            var facesList = facesProp != null ? facesProp.GetValue(maxMesh) as IList<IFace> : null;
            var getFaceMethod = facesList == null ? typeof(IMesh).GetMethod("GetFace", new[] { typeof(int) }) : null;
            object[] faceIdxArg = new object[1];

            int fCursor = 0;
            for (int p = 0; p < primIndices.Count; p++)
            {
                int vOff = primVertOffsets[p];
                var idx = primIndices[p];
                ushort matId = (ushort)primMatSlots[p];
                int triCount = idx.Length / 3;
                for (int t = 0; t < triCount; t++)
                {
                    IFace face;
                    if (facesList != null)
                        face = facesList[fCursor++];
                    else
                    {
                        faceIdxArg[0] = fCursor++;
                        face = (IFace)getFaceMethod.Invoke(maxMesh, faceIdxArg);
                    }
                    face.SetVerts(vOff + idx[t * 3], vOff + idx[t * 3 + 1], vOff + idx[t * 3 + 2]);
                    face.SetEdgeVisFlags(EdgeVisibility.Vis, EdgeVisibility.Vis, EdgeVisibility.Vis);
                    face.MatID = matId;
                }
            }

            // Populate UV Map Channels (1..maxUvChannel)
            if (maxUvChannel > 0)
            {
                maxMesh.SetNumMaps(maxUvChannel + 1, false);
                for (int ch = 1; ch <= maxUvChannel; ch++)
                {
                    maxMesh.SetMapSupport(ch, true);
                    maxMesh.SetNumMapVerts(ch, totalVerts, false);
                    maxMesh.SetNumMapFaces(ch, totalFaces, false, 0);

                    var tv = maxMesh.MapVerts(ch);
                    int mvCursor = 0;
                    for (int p = 0; p < primPositions.Count; p++)
                    {
                        int count = primPositions[p].Length;
                        if (primUVs[p].TryGetValue(ch, out var uvArr) && uvArr.Length == count)
                        {
                            for (int i = 0; i < count; i++)
                                tv[mvCursor++] = _global.Point3.Create(uvArr[i].X, 1.0f - uvArr[i].Y, 0f);
                        }
                        else
                        {
                            for (int i = 0; i < count; i++)
                                tv[mvCursor++] = _global.Point3.Create(0f, 0f, 0f);
                        }
                    }

                    var mf = maxMesh.MapFaces(ch);
                    int mfCursor = 0;
                    for (int p = 0; p < primIndices.Count; p++)
                    {
                        int vOff = primVertOffsets[p];
                        var idx = primIndices[p];
                        int triCount = idx.Length / 3;
                        for (int t = 0; t < triCount; t++)
                        {
                            mf[mfCursor++].SetTVerts(vOff + idx[t * 3], vOff + idx[t * 3 + 1], vOff + idx[t * 3 + 2]);
                        }
                    }
                }
            }

            // Populate Vertex Colors (Channel 0)
            if (anyHasColor)
            {
                maxMesh.SetMapSupport(0, true);
                maxMesh.SetNumMapVerts(0, totalVerts, false);
                maxMesh.SetNumMapFaces(0, totalFaces, false, 0);

                var cv = maxMesh.MapVerts(0);
                int cCursor = 0;
                for (int p = 0; p < primPositions.Count; p++)
                {
                    int count = primPositions[p].Length;
                    var cols = primColors[p];
                    for (int i = 0; i < count; i++)
                    {
                        if (cols != null)
                            cv[cCursor++] = _global.Point3.Create(cols[i].X, cols[i].Y, cols[i].Z);
                        else
                            cv[cCursor++] = _global.Point3.Create(1f, 1f, 1f);
                    }
                }

                var cf = maxMesh.MapFaces(0);
                int cfCursor = 0;
                for (int p = 0; p < primIndices.Count; p++)
                {
                    int vOff = primVertOffsets[p];
                    var idx = primIndices[p];
                    int triCount = idx.Length / 3;
                    for (int t = 0; t < triCount; t++)
                    {
                        cf[cfCursor++].SetTVerts(vOff + idx[t * 3], vOff + idx[t * 3 + 1], vOff + idx[t * 3 + 2]);
                    }
                }
            }

            // Normals / Smoothing
            GltfSceneImport.TracePublic($"GetOrCreateMeshObject: normals anyHasNormals={anyHasNormals}");
            if (anyHasNormals && _opts.ImportNormals)
            {
                try
                {
                    maxMesh.SpecifyNormals();
                    var spec = maxMesh.SpecifiedNormals;
                    if (spec != null)
                    {
                        spec.ClearNormals();
                        spec.SetNumFaces(totalFaces);
                        int nfCursor = 0;
                        for (int p = 0; p < primIndices.Count; p++)
                        {
                            var nrm = primNormals[p];
                            var idx = primIndices[p];
                            int triCount = idx.Length / 3;
                            for (int t = 0; t < triCount; t++)
                            {
                                for (int c = 0; c < 3; c++)
                                {
                                    int localV = idx[t * 3 + c];
                                    var v = (nrm != null && localV < nrm.Length)
                                        ? ConvertDirection(nrm[localV].X, nrm[localV].Y, nrm[localV].Z)
                                        : _global.Point3.Create(0f, 0f, 1f);
                                    spec.SetNormal(nfCursor, c, v);
                                }
                                nfCursor++;
                            }
                        }
                        spec.CheckNormals();
                    }
                }
                catch
                {
                    if (_opts.AutoSmooth)
                    {
                        float rad = _opts.AutoSmoothAngle * (float)(Math.PI / 180.0);
                        maxMesh.AutoSmooth(rad, false, false);
                    }
                }
            }
            else if (_opts.AutoSmooth)
            {
                float rad = _opts.AutoSmoothAngle * (float)(Math.PI / 180.0);
                maxMesh.AutoSmooth(rad, false, false);
            }

            maxMesh.InvalidateGeomCache();
            maxMesh.InvalidateTopologyCache();

            // Assign Material (Single or Multi/Sub-Object)
            if (_opts.ImportMaterials)
            {
                if (usedMaterialIds.Count == 1)
                {
                    int mId = usedMaterialIds[0];
                    if (mId >= 0 && _createdMaterialVars.TryGetValue(mId, out var mVar))
                        assignedMaterialVar = mVar;
                }
                else if (usedMaterialIds.Count > 1)
                {
                    string multiVar = $"jkMulti_{meshIdx}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
                    var msb = new StringBuilder();
                    msb.AppendLine($"{multiVar} = Multimaterial numsubs:{usedMaterialIds.Count} name:\"{EscapeMs((gMesh.Name ?? $"Mesh_{meshIdx}") + "_MultiMtl")}\"");
                    for (int i = 0; i < usedMaterialIds.Count; i++)
                    {
                        int mId = usedMaterialIds[i];
                        if (mId >= 0 && _createdMaterialVars.TryGetValue(mId, out var subVar))
                            msb.AppendLine($"{multiVar}.materialList[{i + 1}] = {subVar}");
                    }
                    ExecMs(msb.ToString());
                    assignedMaterialVar = multiVar;
                }
            }

            if (_opts.InstanceSharedMeshes)
            {
                _sharedMeshObjects[meshIdx] = triObj;
                if (!string.IsNullOrEmpty(assignedMaterialVar)) _meshMultiMaterialVars[meshIdx] = assignedMaterialVar;
            }

            return triObj;
        }

        private static int[] BuildSequentialIndices(int vertCount)
        {
            int[] res = new int[vertCount];
            for (int i = 0; i < vertCount; i++) res[i] = i;
            return res;
        }

        #endregion

        #region Materials

        private string CreateMaxMaterial(int index, GltfMaterial gMat)
        {
            string matName = string.IsNullOrEmpty(gMat.Name) ? $"glTF_Material_{index}" : gMat.Name;
            string safeVar = $"jkMtl_{index}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";

            bool useGltfMtl = false;
            if (_opts.MaterialType == MaterialTargetType.GltfMaterial || _opts.MaterialType == MaterialTargetType.Auto)
            {
                try
                {
                    int isGltfAvail = QueryIntMs("if glTFMaterial != undefined then 1 else 0");
                    useGltfMtl = isGltfAvail == 1;
                }
                catch { useGltfMtl = false; }
            }

            bool useStandard = _opts.MaterialType == MaterialTargetType.Standard;
            bool useCoronaPhysical = false;
            bool useCoronaLegacy = false;

            if (_opts.MaterialType == MaterialTargetType.Corona)
            {
                try
                {
                    if (QueryIntMs("if CoronaPhysicalMtl != undefined then 1 else 0") == 1)
                        useCoronaPhysical = true;
                    else if (QueryIntMs("if CoronaMtl != undefined then 1 else 0") == 1)
                        useCoronaLegacy = true;
                }
                catch { }
            }

            // Pre-split metallicRoughnessTexture into separate Roughness (G=1) & Metalness (B=0) PNGs
            string mrPath = gMat.MetallicRoughnessTexture != null ? ResolveTextureFile(gMat.MetallicRoughnessTexture.Index) : null;
            string roughPath = !string.IsNullOrEmpty(mrPath) ? ExtractChannelPng(mrPath, 1, "_rough") : null;
            string metalPath = !string.IsNullOrEmpty(mrPath) ? ExtractChannelPng(mrPath, 0, "_metal") : null;
            string aoPath = gMat.OcclusionTexture != null ? ResolveTextureFile(gMat.OcclusionTexture.Index) : null;
            if (!string.IsNullOrEmpty(aoPath) && aoPath == mrPath)
                aoPath = ExtractChannelPng(aoPath, 2, "_ao");

            var sb = new StringBuilder();
            if (useGltfMtl)
            {
                sb.AppendLine($"{safeVar} = glTFMaterial name:\"{EscapeMs(matName)}\"");
                sb.AppendLine($"{safeVar}.baseColor = color {F(gMat.BaseColorFactor[0] * 255f)} {F(gMat.BaseColorFactor[1] * 255f)} {F(gMat.BaseColorFactor[2] * 255f)}");
                sb.AppendLine($"try({safeVar}.alpha = {F(gMat.BaseColorFactor[3])})catch()");
                sb.AppendLine($"try({safeVar}.enableMetalness = true; {safeVar}.metalness = {F(gMat.MetallicFactor)})catch()");
                sb.AppendLine($"try({safeVar}.enableRoughness = true; {safeVar}.roughness = {F(gMat.RoughnessFactor)})catch()");
                sb.AppendLine($"try({safeVar}.alphaMode = {(gMat.AlphaMode == "OPAQUE" ? 1 : gMat.AlphaMode == "MASK" ? 2 : 3)})catch()");
                sb.AppendLine($"try({safeVar}.alphaCutoff = {F(gMat.AlphaCutoff)})catch()");
                if (_opts.RespectDoubleSided)
                    sb.AppendLine($"try({safeVar}.doubleSided = {(gMat.DoubleSided ? "true" : "false")})catch()");

                AppendBitmapAssign(sb, $"{safeVar}.baseColorMap", gMat.BaseColorTexture);
                if (!string.IsNullOrEmpty(metalPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.metalnessMap", metalPath, gMat.MetallicRoughnessTexture);
                if (!string.IsNullOrEmpty(roughPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.roughnessMap", roughPath, gMat.MetallicRoughnessTexture);
                if (gMat.NormalTexture != null)
                {
                    sb.AppendLine($"try({safeVar}.enableNormal = true; {safeVar}.normal = {F(gMat.NormalTexture.Scale)})catch()");
                    AppendBitmapAssign(sb, $"{safeVar}.normalMap", gMat.NormalTexture);
                }
                if (!string.IsNullOrEmpty(aoPath))
                {
                    sb.AppendLine($"try({safeVar}.enableAmbientOcclusion = true)catch()");
                    AppendBitmapPathAssign(sb, $"{safeVar}.ambientOcclusionMap", aoPath, gMat.OcclusionTexture);
                }
                if (gMat.EmissiveFactor[0] > 0f || gMat.EmissiveFactor[1] > 0f || gMat.EmissiveFactor[2] > 0f || gMat.EmissiveTexture != null)
                {
                    sb.AppendLine($"try({safeVar}.enableEmission = true; {safeVar}.emissionColor = color {F(gMat.EmissiveFactor[0] * 255f)} {F(gMat.EmissiveFactor[1] * 255f)} {F(gMat.EmissiveFactor[2] * 255f)})catch()");
                    AppendBitmapAssign(sb, $"{safeVar}.emissionMap", gMat.EmissiveTexture);
                }
                if (gMat.ClearcoatFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.enableClearCoat = true; {safeVar}.clearcoat = {F(gMat.ClearcoatFactor)}; {safeVar}.clearcoatRoughness = {F(gMat.ClearcoatRoughnessFactor)})catch()");
                }
                if (gMat.TransmissionFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.enableTransmission = true; {safeVar}.transmission = {F(gMat.TransmissionFactor)})catch()");
                }
                if (gMat.IsUnlit)
                {
                    sb.AppendLine($"try({safeVar}.unlit = true)catch()");
                }
            }
            else if (useCoronaPhysical)
            {
                // Chaos Corona 7+ Physical Material
                sb.AppendLine($"{safeVar} = CoronaPhysicalMtl name:\"{EscapeMs(matName)}\"");
                sb.AppendLine($"try({safeVar}.baseColor = color {F(gMat.BaseColorFactor[0] * 255f)} {F(gMat.BaseColorFactor[1] * 255f)} {F(gMat.BaseColorFactor[2] * 255f)})catch()");
                sb.AppendLine($"try({safeVar}.baseRoughness = {F(gMat.RoughnessFactor)})catch()");
                sb.AppendLine($"try({safeVar}.baseIor = {F(gMat.Ior)})catch()");
                if (gMat.MetallicFactor >= 0.5f || !string.IsNullOrEmpty(metalPath))
                    sb.AppendLine($"try({safeVar}.metalnessMode = 1)catch()");
                else
                    sb.AppendLine($"try({safeVar}.metalnessMode = 0)catch()");

                AppendBitmapAssign(sb, $"{safeVar}.baseTexmap", gMat.BaseColorTexture);
                if (!string.IsNullOrEmpty(roughPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.baseRoughnessTexmap", roughPath, gMat.MetallicRoughnessTexture);
                if (!string.IsNullOrEmpty(metalPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.metalnessTexmap", metalPath, gMat.MetallicRoughnessTexture);

                if (gMat.NormalTexture != null)
                {
                    string nPath = ResolveTextureFile(gMat.NormalTexture.Index);
                    if (!string.IsNullOrEmpty(nPath))
                    {
                        string texVar = safeVar + "_nrm";
                        AppendBitmapVar(sb, texVar, nPath, gMat.NormalTexture);
                        sb.AppendLine($"try(local cn = CoronaNormal(); cn.normalMap = {texVar}; cn.multiplier = {F(gMat.NormalTexture.Scale)}; {safeVar}.baseBumpTexmap = cn; {safeVar}.baseBumpMapAmount = 1.0)catch(try({safeVar}.baseBumpTexmap = Normal_Bump normal_map:{texVar} mult_spin:{F(gMat.NormalTexture.Scale)})catch())");
                    }
                }

                if (gMat.EmissiveFactor[0] > 0f || gMat.EmissiveFactor[1] > 0f || gMat.EmissiveFactor[2] > 0f || gMat.EmissiveTexture != null)
                {
                    sb.AppendLine($"try({safeVar}.selfIllumLevel = {F(gMat.EmissiveStrength)})catch()");
                    sb.AppendLine($"try({safeVar}.selfIllumColor = color {F(gMat.EmissiveFactor[0] * 255f)} {F(gMat.EmissiveFactor[1] * 255f)} {F(gMat.EmissiveFactor[2] * 255f)})catch()");
                    AppendBitmapAssign(sb, $"{safeVar}.selfIllumTexmap", gMat.EmissiveTexture);
                }

                if (gMat.ClearcoatFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.clearcoatAmount = {F(gMat.ClearcoatFactor)}; {safeVar}.clearcoatRoughness = {F(gMat.ClearcoatRoughnessFactor)})catch()");
                }

                if (gMat.TransmissionFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.refractionAmount = {F(gMat.TransmissionFactor)})catch()");
                }

                if (gMat.AnisotropyStrength > 0f)
                {
                    sb.AppendLine($"try({safeVar}.baseAnisotropy = {F(gMat.AnisotropyStrength)})catch()");
                }

                if (gMat.BaseColorTexture != null && (gMat.AlphaMode == "MASK" || gMat.AlphaMode == "BLEND"))
                {
                    string baseTexPath = ResolveTextureFile(gMat.BaseColorTexture.Index);
                    if (!string.IsNullOrEmpty(baseTexPath))
                    {
                        string alphaVar = safeVar + "_alpha";
                        AppendBitmapVar(sb, alphaVar, baseTexPath, gMat.BaseColorTexture);
                        sb.AppendLine($"{alphaVar}.monoOutput = 1");
                        sb.AppendLine($"{alphaVar}.alphaSource = 0");
                        sb.AppendLine($"try({safeVar}.opacityTexmap = {alphaVar})catch()");
                    }
                }
            }
            else if (useCoronaLegacy)
            {
                // Legacy CoronaMtl (Corona 6 and earlier)
                sb.AppendLine($"{safeVar} = CoronaMtl name:\"{EscapeMs(matName)}\"");
                sb.AppendLine($"try({safeVar}.colorDiffuse = color {F(gMat.BaseColorFactor[0] * 255f)} {F(gMat.BaseColorFactor[1] * 255f)} {F(gMat.BaseColorFactor[2] * 255f)})catch()");
                sb.AppendLine($"try({safeVar}.levelReflect = {(gMat.MetallicFactor > 0.5f ? "1.0" : "1.0")}; {safeVar}.reflectGlossiness = {F(1f - gMat.RoughnessFactor)})catch()");
                sb.AppendLine($"try({safeVar}.fresnelIor = {(gMat.MetallicFactor > 0.5f ? "25.0" : F(gMat.Ior))})catch()");
                AppendBitmapAssign(sb, $"{safeVar}.texmapDiffuse", gMat.BaseColorTexture);
                if (gMat.NormalTexture != null)
                {
                    string nPath = ResolveTextureFile(gMat.NormalTexture.Index);
                    if (!string.IsNullOrEmpty(nPath))
                    {
                        string texVar = safeVar + "_nrm";
                        AppendBitmapVar(sb, texVar, nPath, gMat.NormalTexture);
                        sb.AppendLine($"try(local cn = CoronaNormal(); cn.normalMap = {texVar}; {safeVar}.texmapBump = cn)catch(try({safeVar}.texmapBump = Normal_Bump normal_map:{texVar})catch())");
                    }
                }
                if (gMat.EmissiveFactor[0] > 0f || gMat.EmissiveFactor[1] > 0f || gMat.EmissiveFactor[2] > 0f || gMat.EmissiveTexture != null)
                {
                    sb.AppendLine($"try({safeVar}.levelSelfIllum = {F(gMat.EmissiveStrength)}; {safeVar}.colorSelfIllum = color {F(gMat.EmissiveFactor[0] * 255f)} {F(gMat.EmissiveFactor[1] * 255f)} {F(gMat.EmissiveFactor[2] * 255f)})catch()");
                    AppendBitmapAssign(sb, $"{safeVar}.texmapSelfIllum", gMat.EmissiveTexture);
                }
            }
            else if (useStandard)
            {
                sb.AppendLine($"{safeVar} = Standardmaterial name:\"{EscapeMs(matName)}\"");
                sb.AppendLine($"{safeVar}.diffuse = color {F(gMat.BaseColorFactor[0] * 255f)} {F(gMat.BaseColorFactor[1] * 255f)} {F(gMat.BaseColorFactor[2] * 255f)}");
                sb.AppendLine($"try({safeVar}.twoSided = {(gMat.DoubleSided && _opts.RespectDoubleSided ? "true" : "false")})catch()");
                if (gMat.AlphaMode == "BLEND")
                    sb.AppendLine($"try({safeVar}.opacity = {F(gMat.BaseColorFactor[3] * 100f)})catch()");
                AppendBitmapAssign(sb, $"{safeVar}.diffuseMap", gMat.BaseColorTexture);
                AppendBitmapAssign(sb, $"{safeVar}.bumpMap", gMat.NormalTexture);
                AppendBitmapAssign(sb, $"{safeVar}.selfIllumMap", gMat.EmissiveTexture);
            }
            else
            {
                // Autodesk Physical Material (full PBR)
                sb.AppendLine($"{safeVar} = PhysicalMaterial name:\"{EscapeMs(matName)}\"");
                sb.AppendLine($"{safeVar}.base_color = color {F(gMat.BaseColorFactor[0] * 255f)} {F(gMat.BaseColorFactor[1] * 255f)} {F(gMat.BaseColorFactor[2] * 255f)}");
                sb.AppendLine($"{safeVar}.metalness = {F(gMat.MetallicFactor)}");
                sb.AppendLine($"{safeVar}.roughness = {F(gMat.RoughnessFactor)}");
                sb.AppendLine($"try({safeVar}.trans_ior = {F(gMat.Ior)})catch()");

                if (gMat.EmissiveFactor[0] > 0f || gMat.EmissiveFactor[1] > 0f || gMat.EmissiveFactor[2] > 0f || gMat.EmissiveTexture != null)
                {
                    sb.AppendLine($"try({safeVar}.emission = {F(gMat.EmissiveStrength)})catch()");
                    sb.AppendLine($"try({safeVar}.emit_color = color {F(gMat.EmissiveFactor[0] * 255f)} {F(gMat.EmissiveFactor[1] * 255f)} {F(gMat.EmissiveFactor[2] * 255f)})catch()");
                }

                if (gMat.ClearcoatFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.coating = {F(gMat.ClearcoatFactor)}; {safeVar}.coat_roughness = {F(gMat.ClearcoatRoughnessFactor)})catch()");
                }

                if (gMat.TransmissionFactor > 0f)
                {
                    sb.AppendLine($"try({safeVar}.transparency = {F(gMat.TransmissionFactor)})catch()");
                }
                else if (gMat.AlphaMode == "BLEND" && gMat.BaseColorFactor[3] < 1f)
                {
                    sb.AppendLine($"try({safeVar}.transparency = {F(1f - gMat.BaseColorFactor[3])})catch()");
                }

                if (gMat.AnisotropyStrength > 0f)
                {
                    sb.AppendLine($"try({safeVar}.anisotropy = {F(gMat.AnisotropyStrength)})catch()");
                }

                AppendBitmapAssign(sb, $"{safeVar}.base_color_map", gMat.BaseColorTexture);
                if (!string.IsNullOrEmpty(roughPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.roughness_map", roughPath, gMat.MetallicRoughnessTexture);
                if (!string.IsNullOrEmpty(metalPath))
                    AppendBitmapPathAssign(sb, $"{safeVar}.metalness_map", metalPath, gMat.MetallicRoughnessTexture);
                AppendBitmapAssign(sb, $"{safeVar}.emit_color_map", gMat.EmissiveTexture);

                if (gMat.BaseColorTexture != null && (gMat.AlphaMode == "MASK" || gMat.AlphaMode == "BLEND"))
                {
                    string baseTexPath = ResolveTextureFile(gMat.BaseColorTexture.Index);
                    if (!string.IsNullOrEmpty(baseTexPath))
                    {
                        string alphaVar = safeVar + "_alpha";
                        AppendBitmapVar(sb, alphaVar, baseTexPath, gMat.BaseColorTexture);
                        sb.AppendLine($"{alphaVar}.monoOutput = 1");
                        sb.AppendLine($"{alphaVar}.alphaSource = 0");
                        sb.AppendLine($"try({safeVar}.cutout_map = {alphaVar})catch()");
                    }
                }

                if (gMat.NormalTexture != null)
                {
                    string nPath = ResolveTextureFile(gMat.NormalTexture.Index);
                    if (!string.IsNullOrEmpty(nPath))
                    {
                        string texVar = safeVar + "_nrm";
                        AppendBitmapVar(sb, texVar, nPath, gMat.NormalTexture);
                        sb.AppendLine($"try({safeVar}.bump_map = Normal_Bump normal_map:{texVar} mult_spin:{F(gMat.NormalTexture.Scale)}; {safeVar}.bump_map_amt = 1.0)catch()");
                    }
                }
            }

            sb.AppendLine($"try(showTextureMap {safeVar} true)catch()");
            ExecMs(sb.ToString());
            return safeVar;
        }

        private string ExtractChannelPng(string srcPath, int bgraOffset, string suffix)
        {
            string key = srcPath + "|" + suffix;
            if (_extractedChannelPaths.TryGetValue(key, out string cached) && File.Exists(cached))
                return cached;

            try
            {
                string dir = Path.GetDirectoryName(srcPath) ?? "";
                string baseName = Path.GetFileNameWithoutExtension(srcPath);
                string outPath = Path.Combine(dir, baseName + suffix + ".png");

                using (var srcBmp = new System.Drawing.Bitmap(srcPath))
                using (var argbBmp = srcBmp.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppArgb
                    ? new System.Drawing.Bitmap(srcBmp)
                    : srcBmp.Clone(new System.Drawing.Rectangle(0, 0, srcBmp.Width, srcBmp.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var dstBmp = new System.Drawing.Bitmap(argbBmp.Width, argbBmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    var rect = new System.Drawing.Rectangle(0, 0, argbBmp.Width, argbBmp.Height);
                    var srcData = argbBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var dstData = dstBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        int byteCount = Math.Abs(srcData.Stride) * argbBmp.Height;
                        byte[] srcBytes = new byte[byteCount];
                        byte[] dstBytes = new byte[byteCount];
                        System.Runtime.InteropServices.Marshal.Copy(srcData.Scan0, srcBytes, 0, byteCount);

                        for (int i = 0; i < byteCount; i += 4)
                        {
                            byte val = srcBytes[i + bgraOffset];
                            dstBytes[i + 0] = val; // B
                            dstBytes[i + 1] = val; // G
                            dstBytes[i + 2] = val; // R
                            dstBytes[i + 3] = 255; // A
                        }
                        System.Runtime.InteropServices.Marshal.Copy(dstBytes, 0, dstData.Scan0, byteCount);
                    }
                    finally
                    {
                        argbBmp.UnlockBits(srcData);
                        dstBmp.UnlockBits(dstData);
                    }
                    dstBmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                }

                _extractedChannelPaths[key] = outPath;
                return outPath;
            }
            catch
            {
                return srcPath;
            }
        }

        private void AppendBitmapAssign(StringBuilder sb, string propPath, GltfTextureInfo info)
        {
            if (info == null) return;
            string path = ResolveTextureFile(info.Index);
            if (string.IsNullOrEmpty(path)) return;
            AppendBitmapPathAssign(sb, propPath, path, info);
        }

        private void AppendBitmapPathAssign(StringBuilder sb, string propPath, string filePath, GltfTextureInfo info)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            string varName = "jkTex_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AppendBitmapVar(sb, varName, filePath, info);
            sb.AppendLine($"try({propPath} = {varName})catch()");
        }

        private void AppendBitmapVar(StringBuilder sb, string varName, string filePath, GltfTextureInfo info)
        {
            int uvChannel = (info.Transform?.TexCoord ?? info.TexCoord) + 1;
            sb.AppendLine($"{varName} = Bitmaptexture filename:\"{EscapeMs(filePath)}\"");
            sb.AppendLine($"{varName}.coords.mapChannel = {uvChannel}");

            if (_opts.ApplyTextureTransform && info.Transform != null)
            {
                var tt = info.Transform;
                sb.AppendLine($"{varName}.coords.U_Offset = {F(tt.Offset[0])}");
                sb.AppendLine($"{varName}.coords.V_Offset = {F(-tt.Offset[1])}");
                sb.AppendLine($"{varName}.coords.U_Tiling = {F(tt.Scale[0])}");
                sb.AppendLine($"{varName}.coords.V_Tiling = {F(tt.Scale[1])}");
                sb.AppendLine($"{varName}.coords.W_Angle = {F((float)(tt.Rotation * 180.0 / Math.PI))}");
            }
        }

        #endregion

        #region Cameras & Lights

        private IINode CreateCameraNode(int camIdx, string name)
        {
            var cam = _doc.Cameras[camIdx];
            var camObj = _ip.CreateInstance(SClass_ID.Camera, _global.Class_ID.Create((uint)BuiltInClassIDA.SIMPLE_CAM_CLASS_ID, 0)) as IObject;
            var node = CreateNode(camObj, name);
            uint h = node.Handle;
            if (cam.Type == "orthographic")
            {
                ExecMs($"try((maxOps.getNodeByHandle {h}).orthoProjection = true; (maxOps.getNodeByHandle {h}).nearclip = {F(cam.ZNear * _unitScale)}; (maxOps.getNodeByHandle {h}).farclip = {F(cam.ZFar * _unitScale)})catch()");
            }
            else
            {
                float fovDeg = (float)(cam.YFov * 180.0 / Math.PI);
                ExecMs($"try((maxOps.getNodeByHandle {h}).fov = {F(fovDeg)}; (maxOps.getNodeByHandle {h}).nearclip = {F(cam.ZNear * _unitScale)}; (maxOps.getNodeByHandle {h}).farclip = {F(cam.ZFar * _unitScale)})catch()");
            }
            return node;
        }

        private IINode CreateLightNode(int lightIdx, string name)
        {
            var l = _doc.Lights[lightIdx];
            uint cid = (uint)BuiltInClassIDA.OMNI_LIGHT_CLASS_ID;
            if (l.Type == "directional") cid = (uint)BuiltInClassIDA.DIR_LIGHT_CLASS_ID;
            else if (l.Type == "spot") cid = (uint)BuiltInClassIDA.FSPOT_LIGHT_CLASS_ID;

            var lightObj = _ip.CreateInstance(SClass_ID.Light, _global.Class_ID.Create(cid, 0)) as IObject;
            var node = CreateNode(lightObj, name);
            uint h = node.Handle;
            string col = $"color {F(l.Color[0] * 255f)} {F(l.Color[1] * 255f)} {F(l.Color[2] * 255f)}";
            var sb = new StringBuilder();
            sb.AppendLine($"try(");
            sb.AppendLine($"  local lNode = maxOps.getNodeByHandle {h}");
            sb.AppendLine($"  lNode.rgb = {col}");
            sb.AppendLine($"  lNode.multiplier = {F(l.Intensity)}");
            if (l.Type == "spot")
            {
                float hotDeg = (float)(l.InnerConeAngle * 180.0 / Math.PI) * 2f;
                float fallDeg = (float)(l.OuterConeAngle * 180.0 / Math.PI) * 2f;
                sb.AppendLine($"  lNode.hotspot = {F(hotDeg)}");
                sb.AppendLine($"  lNode.falloff = {F(Math.Max(hotDeg + 1f, fallDeg))}");
            }
            sb.AppendLine($")catch()");
            ExecMs(sb.ToString());
            return node;
        }

        #endregion

        #region Skins, Morph Targets & Animations

        private void ApplySkins()
        {
            for (int nIdx = 0; nIdx < _doc.Nodes.Count; nIdx++)
            {
                var gNode = _doc.Nodes[nIdx];
                if (gNode.Skin < 0 || gNode.Skin >= _doc.Skins.Count) continue;
                if (gNode.Mesh < 0 || gNode.Mesh >= _doc.Meshes.Count) continue;
                if (!_nodeMap.TryGetValue(nIdx, out var meshMaxNode)) continue;

                var skin = _doc.Skins[gNode.Skin];
                var gMesh = _doc.Meshes[gNode.Mesh];

                // Collect JOINTS_0 and WEIGHTS_0 across primitives
                var allJoints = new List<int[]>();
                var allWeights = new List<Vec4[]>();
                var vertCounts = new List<int>();
                int totalVerts = 0;

                foreach (var prim in gMesh.Primitives)
                {
                    if (prim.HasDraco || prim.Mode != 4) continue;
                    if (!prim.Attributes.TryGetValue("POSITION", out int pAcc)) continue;
                    int vCount = _doc.Accessors[pAcc].Count;

                    int[] jData = prim.Attributes.TryGetValue("JOINTS_0", out int jAcc) ? _doc.ReadJointIndices(jAcc, out _) : null;
                    Vec4[] wData = prim.Attributes.TryGetValue("WEIGHTS_0", out int wAcc) ? _doc.ReadVec4(wAcc, 0f) : null;

                    vertCounts.Add(vCount);
                    allJoints.Add(jData);
                    allWeights.Add(wData);
                    totalVerts += vCount;
                }

                if (totalVerts == 0 || skin.Joints.Count == 0) continue;

                uint meshHandle = meshMaxNode.Handle;
                var sb = new StringBuilder();
                sb.AppendLine($"local mNode = maxOps.getNodeByHandle {meshHandle}");
                sb.AppendLine($"local sk = Skin()");
                sb.AppendLine($"addModifier mNode sk");
                sb.AppendLine($"max modify mode");
                sb.AppendLine($"select mNode");
                sb.AppendLine($"modPanel.setCurrentObject sk");

                var jointIdxToBoneId = new Dictionary<int, int>();
                int boneCounter = 1;
                for (int j = 0; j < skin.Joints.Count; j++)
                {
                    int jNodeIdx = skin.Joints[j];
                    if (_nodeMap.TryGetValue(jNodeIdx, out var bNode))
                    {
                        sb.AppendLine($"skinOps.addBone sk (maxOps.getNodeByHandle {bNode.Handle}) {(j == skin.Joints.Count - 1 ? 1 : 0)}");
                        jointIdxToBoneId[j] = boneCounter++;
                    }
                }

                // Set vertex weights in chunks
                int vBase = 1; // 1-based in MAXScript
                for (int p = 0; p < vertCounts.Count; p++)
                {
                    int vCount = vertCounts[p];
                    var jData = allJoints[p];
                    var wData = allWeights[p];

                    if (jData != null && wData != null)
                    {
                        for (int v = 0; v < vCount; v++)
                        {
                            var w = wData[v];
                            float sum = w.X + w.Y + w.Z + w.W;
                            if (sum <= 1e-6f) continue;

                            var bIds = new List<string>();
                            var bWts = new List<string>();
                            float[] ws = { w.X / sum, w.Y / sum, w.Z / sum, w.W / sum };

                            for (int k = 0; k < 4; k++)
                            {
                                if (ws[k] > 0.0001f)
                                {
                                    int jLocal = jData[v * 4 + k];
                                    if (jointIdxToBoneId.TryGetValue(jLocal, out int bId))
                                    {
                                        bIds.Add(bId.ToString());
                                        bWts.Add(F(ws[k]));
                                    }
                                }
                            }

                            if (bIds.Count > 0)
                            {
                                sb.AppendLine($"skinOps.ReplaceVertexWeights sk {vBase + v} #({string.Join(",", bIds)}) #({string.Join(",", bWts)})");
                            }
                        }
                    }
                    vBase += vCount;
                }

                ExecMs(sb.ToString());
            }
        }

        private void ApplyMorphTargets()
        {
            for (int nIdx = 0; nIdx < _doc.Nodes.Count; nIdx++)
            {
                var gNode = _doc.Nodes[nIdx];
                if (gNode.Mesh < 0 || gNode.Mesh >= _doc.Meshes.Count) continue;
                if (!_nodeMap.TryGetValue(nIdx, out var baseNode)) continue;

                var gMesh = _doc.Meshes[gNode.Mesh];
                int targetCount = 0;
                foreach (var p in gMesh.Primitives)
                    if (p.Targets.Count > targetCount) targetCount = p.Targets.Count;

                if (targetCount == 0) continue;

                // Build Morpher modifier with target meshes
                uint baseHandle = baseNode.Handle;
                var sb = new StringBuilder();
                sb.AppendLine($"local baseN = maxOps.getNodeByHandle {baseHandle}");
                sb.AppendLine($"local mrph = Morpher()");
                sb.AppendLine($"addModifier baseN mrph");

                int maxChannels = Math.Min(targetCount, 100);
                var targetHandles = new List<uint>();

                for (int t = 0; t < maxChannels; t++)
                {
                    // Create a temporary morph target mesh with delta positions
                    var triObj = _ip.CreateInstance(SClass_ID.Geomobject, _global.Class_ID.Create((uint)BuiltInClassIDA.TRIOBJ_CLASS_ID, 0)) as ITriObject;
                    if (triObj == null) continue;

                    var baseTri = baseNode.ObjectRef.FindBaseObject() as ITriObject;
                    if (baseTri == null) continue;

                    triObj.Mesh.DeepCopy(baseTri.Mesh, 0xFFFFFFFFu);
                    int vCursor = 0;
                    foreach (var prim in gMesh.Primitives)
                    {
                        if (prim.HasDraco || prim.Mode != 4) continue;
                        if (!prim.Attributes.TryGetValue("POSITION", out int posAcc)) continue;
                        int vCount = _doc.Accessors[posAcc].Count;

                        if (t < prim.Targets.Count && prim.Targets[t].TryGetValue("POSITION", out int deltaAcc))
                        {
                            var deltas = _doc.ReadVec3(deltaAcc);
                            for (int v = 0; v < vCount && v < deltas.Length; v++)
                            {
                                var cur = triObj.Mesh.GetVert(vCursor + v);
                                var d = ConvertPoint(deltas[v].X, deltas[v].Y, deltas[v].Z);
                                triObj.Mesh.SetVert(vCursor + v, _global.Point3.Create(cur.X + d.X, cur.Y + d.Y, cur.Z + d.Z));
                            }
                        }
                        vCursor += vCount;
                    }

                    var tgtNode = CreateNode(triObj, $"{baseNode.Name}_Morph_{t}");
                    targetHandles.Add(tgtNode.Handle);

                    float defWeight = 0f;
                    if (gNode.Weights != null && t < gNode.Weights.Length) defWeight = gNode.Weights[t] * 100f;
                    else if (gMesh.Weights != null && t < gMesh.Weights.Length) defWeight = gMesh.Weights[t] * 100f;

                    sb.AppendLine($"WM3_MC_BuildFromNode mrph {t + 1} (maxOps.getNodeByHandle {tgtNode.Handle})");
                    sb.AppendLine($"WM3_MC_SetValue mrph {t + 1} {F(defWeight)}");
                    sb.AppendLine($"delete (maxOps.getNodeByHandle {tgtNode.Handle})");
                }

                ExecMs(sb.ToString());
            }
        }

        private void ApplyAnimations()
        {
            int fps = _opts.AnimationFps > 0 ? _opts.AnimationFps : 30;
            try
            {
                if (_opts.AnimationFps == 0)
                    fps = Math.Max(1, QueryIntMs("frameRate"));
                else
                    ExecMs($"frameRate = {fps}");
            }
            catch { }

            int startAnim = _opts.SelectedAnimationIndex >= 0 && _opts.SelectedAnimationIndex < _doc.Animations.Count
                ? _opts.SelectedAnimationIndex : 0;
            int endAnim = _opts.SelectedAnimationIndex >= 0 && _opts.SelectedAnimationIndex < _doc.Animations.Count
                ? _opts.SelectedAnimationIndex + 1 : _doc.Animations.Count;

            float maxTimeSec = 0f;
            float timeOffsetSec = 0f;

            for (int aIdx = startAnim; aIdx < endAnim; aIdx++)
            {
                var anim = _doc.Animations[aIdx];
                float clipMaxSec = 0f;

                var sb = new StringBuilder();
                sb.AppendLine("animate on (");

                foreach (var ch in anim.Channels)
                {
                    if (ch.TargetNode < 0 || ch.Sampler < 0 || ch.Sampler >= anim.Samplers.Count) continue;
                    if (!_nodeMap.TryGetValue(ch.TargetNode, out var maxNode)) continue;

                    var sampler = anim.Samplers[ch.Sampler];
                    float[] times = _doc.ReadScalarFloat(sampler.Input);
                    if (times.Length == 0) continue;

                    float tEnd = times[times.Length - 1];
                    if (tEnd > clipMaxSec) clipMaxSec = tEnd;

                    bool isCubic = sampler.Interpolation == "CUBICSPLINE";
                    uint h = maxNode.Handle;

                    if (ch.TargetPath == "translation")
                    {
                        var vals = _doc.ReadVec3(sampler.Output);
                        int stride = isCubic ? 3 : 1;
                        int valOffset = isCubic ? 1 : 0;

                        for (int k = 0; k < times.Length; k++)
                        {
                            int vi = k * stride + valOffset;
                            if (vi >= vals.Length) break;
                            float frame = (timeOffsetSec + times[k]) * fps;
                            var p = ConvertPoint(vals[vi].X, vals[vi].Y, vals[vi].Z);
                            sb.AppendLine($"  at time {F(frame)} ((maxOps.getNodeByHandle {h}).pos.controller.value = [{F(p.X)}, {F(p.Y)}, {F(p.Z)}])");
                        }
                    }
                    else if (ch.TargetPath == "rotation")
                    {
                        var vals = _doc.ReadVec4(sampler.Output);
                        int stride = isCubic ? 3 : 1;
                        int valOffset = isCubic ? 1 : 0;

                        for (int k = 0; k < times.Length; k++)
                        {
                            int vi = k * stride + valOffset;
                            if (vi >= vals.Length) break;
                            float frame = (timeOffsetSec + times[k]) * fps;
                            float qx = vals[vi].X, qy = vals[vi].Y, qz = vals[vi].Z, qw = vals[vi].W;
                            if (_opts.ConvertYUpToZUp) (qy, qz) = (-qz, qy);
                            sb.AppendLine($"  at time {F(frame)} ((maxOps.getNodeByHandle {h}).rotation.controller.value = (quat {F(-qx)} {F(-qy)} {F(-qz)} {F(qw)}))");
                        }
                    }
                    else if (ch.TargetPath == "scale")
                    {
                        var vals = _doc.ReadVec3(sampler.Output);
                        int stride = isCubic ? 3 : 1;
                        int valOffset = isCubic ? 1 : 0;

                        for (int k = 0; k < times.Length; k++)
                        {
                            int vi = k * stride + valOffset;
                            if (vi >= vals.Length) break;
                            float frame = (timeOffsetSec + times[k]) * fps;
                            float sx = vals[vi].X, sy = vals[vi].Y, sz = vals[vi].Z;
                            if (_opts.ConvertYUpToZUp) (sy, sz) = (sz, sy);
                            sb.AppendLine($"  at time {F(frame)} ((maxOps.getNodeByHandle {h}).scale.controller.value = [{F(sx)}, {F(sy)}, {F(sz)}])");
                        }
                    }
                    else if (ch.TargetPath == "weights")
                    {
                        var vals = _doc.ReadScalarFloat(sampler.Output);
                        int morphCount = vals.Length / Math.Max(1, times.Length);
                        if (isCubic) morphCount /= 3;
                        for (int k = 0; k < times.Length; k++)
                        {
                            float frame = (timeOffsetSec + times[k]) * fps;
                            for (int m = 0; m < morphCount && m < 100; m++)
                            {
                                int vi = isCubic ? (k * 3 + 1) * morphCount + m : k * morphCount + m;
                                if (vi >= vals.Length) break;
                                sb.AppendLine($"  at time {F(frame)} (try(WM3_MC_SetValue (maxOps.getNodeByHandle {h}).modifiers[#Morpher] {m + 1} {F(vals[vi] * 100f)})catch())");
                            }
                        }
                    }
                }

                sb.AppendLine(")");
                ExecMs(sb.ToString());

                timeOffsetSec += clipMaxSec + 0.5f;
                if (timeOffsetSec > maxTimeSec) maxTimeSec = timeOffsetSec;
            }

            if (_opts.AdjustSceneTimeRange && maxTimeSec > 0f)
            {
                int endFrame = Math.Max(1, (int)Math.Ceiling(maxTimeSec * fps));
                ExecMs($"animationRange = interval 0 {endFrame}");
            }
        }

        #endregion

        #region Max Helpers

        private IINode CreateNode(IObject obj, string name)
        {
            var node = _ip.CreateObjectNode(obj);
            if (node != null && !string.IsNullOrEmpty(name))
                node.Name = name;
            return node;
        }

        private static void ExecMs(string cmd)
        {
            MaxscriptSDK.ExecuteMaxscriptCommand(cmd, MaxscriptSDK.ScriptSource.NonEmbedded);
        }

        private static int QueryIntMs(string cmd)
        {
            return MaxscriptSDK.ExecuteIntMaxscriptQuery(cmd, MaxscriptSDK.ScriptSource.NonEmbedded);
        }

        private static float QueryFloatMs(string cmd)
        {
            return Convert.ToSingle(MaxscriptSDK.ExecuteFloatMaxscriptQuery(cmd, MaxscriptSDK.ScriptSource.NonEmbedded));
        }

        #endregion

        #region Formatting Helpers

        private static string F(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return "0.0";
            return v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string EscapeMs(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        #endregion
    }
}
