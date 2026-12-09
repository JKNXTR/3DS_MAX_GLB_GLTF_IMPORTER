using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace JK_glTF_Importer
{
    public struct Vec2
    {
        public float X, Y;
        public Vec2(float x, float y) { X = x; Y = y; }
    }

    public struct Vec3
    {
        public float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
    }

    public struct Vec4
    {
        public float X, Y, Z, W;
        public Vec4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
    }

    public struct Mat4
    {
        // Column-major as in glTF specification
        public float[] M;
        public static Mat4 Identity => new Mat4
        {
            M = new float[]
            {
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1
            }
        };
    }

    public class GltfTextureTransform
    {
        public float[] Offset = new float[] { 0f, 0f };
        public float Rotation = 0f;
        public float[] Scale = new float[] { 1f, 1f };
        public int? TexCoord;
    }

    public class GltfTextureInfo
    {
        public int Index = -1;
        public int TexCoord = 0;
        public float Scale = 1.0f;     // for normalTexture
        public float Strength = 1.0f;  // for occlusionTexture
        public GltfTextureTransform Transform;
    }

    public class GltfMaterial
    {
        public string Name;
        public float[] BaseColorFactor = new float[] { 1f, 1f, 1f, 1f };
        public GltfTextureInfo BaseColorTexture;
        public float MetallicFactor = 1f;
        public float RoughnessFactor = 1f;
        public GltfTextureInfo MetallicRoughnessTexture;

        public GltfTextureInfo NormalTexture;
        public GltfTextureInfo OcclusionTexture;
        public GltfTextureInfo EmissiveTexture;
        public float[] EmissiveFactor = new float[] { 0f, 0f, 0f };
        public float EmissiveStrength = 1.0f; // KHR_materials_emissive_strength

        public string AlphaMode = "OPAQUE"; // OPAQUE, MASK, BLEND
        public float AlphaCutoff = 0.5f;
        public bool DoubleSided = false;

        // Extensions
        public bool IsUnlit = false;
        public float Ior = 1.5f;
        public float TransmissionFactor = 0f;
        public GltfTextureInfo TransmissionTexture;
        public float ClearcoatFactor = 0f;
        public float ClearcoatRoughnessFactor = 0f;
        public GltfTextureInfo ClearcoatTexture;
        public GltfTextureInfo ClearcoatRoughnessTexture;
        public GltfTextureInfo ClearcoatNormalTexture;
        public float[] SheenColorFactor = new float[] { 0f, 0f, 0f };
        public float SheenRoughnessFactor = 0f;
        public float SpecularFactor = 1f;
        public float[] SpecularColorFactor = new float[] { 1f, 1f, 1f };
        public float AnisotropyStrength = 0f;
        public float AnisotropyRotation = 0f;
        public float IridescenceFactor = 0f;
    }

    public class GltfImage
    {
        public string Name;
        public string Uri;
        public string MimeType;
        public int BufferView = -1;
        public byte[] DecodedBytes;
    }

    public class GltfSampler
    {
        public int MagFilter = 9729;
        public int MinFilter = 9987;
        public int WrapS = 10497; // REPEAT
        public int WrapT = 10497; // REPEAT
    }

    public class GltfTexture
    {
        public string Name;
        public int Sampler = -1;
        public int Source = -1;
    }

    public class GltfPrimitive
    {
        public Dictionary<string, int> Attributes = new Dictionary<string, int>();
        public int Indices = -1;
        public int Material = -1;
        public int Mode = 4; // 4 = TRIANGLES
        public List<Dictionary<string, int>> Targets = new List<Dictionary<string, int>>();
        public bool HasDraco = false;
    }

    public class GltfMesh
    {
        public string Name;
        public List<GltfPrimitive> Primitives = new List<GltfPrimitive>();
        public float[] Weights;
        public Dictionary<string, object> Extras;
    }

    public class GltfSkin
    {
        public string Name;
        public int InverseBindMatrices = -1;
        public int Skeleton = -1;
        public List<int> Joints = new List<int>();
    }

    public class GltfCamera
    {
        public string Name;
        public string Type = "perspective";
        public float YFov = 0.785398f; // 45 deg
        public float AspectRatio = 0f;
        public float ZNear = 0.1f;
        public float ZFar = 1000f;
        public float XMag = 1f;
        public float YMag = 1f;
    }

    public class GltfLight
    {
        public string Name;
        public string Type = "point"; // directional, point, spot
        public float[] Color = new float[] { 1f, 1f, 1f };
        public float Intensity = 1f;
        public float Range = 0f;
        public float InnerConeAngle = 0f;
        public float OuterConeAngle = 0.785398f;
    }

    public class GltfNode
    {
        public string Name;
        public List<int> Children = new List<int>();
        public int Mesh = -1;
        public int Skin = -1;
        public int Camera = -1;
        public int Light = -1; // KHR_lights_punctual
        public float[] Matrix;
        public float[] Translation;
        public float[] Rotation; // xyzw quaternion
        public float[] Scale;
        public float[] Weights;
        public Dictionary<string, int> GpuInstanceAttributes; // EXT_mesh_gpu_instancing
        public Dictionary<string, object> Extras;
    }

    public class GltfScene
    {
        public string Name;
        public List<int> Nodes = new List<int>();
    }

    public class GltfAnimationSampler
    {
        public int Input = -1;
        public int Output = -1;
        public string Interpolation = "LINEAR"; // LINEAR, STEP, CUBICSPLINE
    }

    public class GltfAnimationChannel
    {
        public int Sampler = -1;
        public int TargetNode = -1;
        public string TargetPath; // translation, rotation, scale, weights
    }

    public class GltfAnimation
    {
        public string Name;
        public List<GltfAnimationSampler> Samplers = new List<GltfAnimationSampler>();
        public List<GltfAnimationChannel> Channels = new List<GltfAnimationChannel>();
    }

    public class GltfSparseIndices
    {
        public int BufferView = -1;
        public int ByteOffset = 0;
        public int ComponentType = 5123;
    }

    public class GltfSparseValues
    {
        public int BufferView = -1;
        public int ByteOffset = 0;
    }

    public class GltfSparse
    {
        public int Count = 0;
        public GltfSparseIndices Indices;
        public GltfSparseValues Values;
    }

    public class GltfAccessor
    {
        public int BufferView = -1;
        public int ByteOffset = 0;
        public int ComponentType = 5126; // FLOAT
        public bool Normalized = false;
        public int Count = 0;
        public string Type = "SCALAR";
        public GltfSparse Sparse;
    }

    public class GltfBufferView
    {
        public int Buffer = 0;
        public int ByteOffset = 0;
        public int ByteLength = 0;
        public int ByteStride = 0;
    }

    public class GltfDocument
    {
        public string FilePath;
        public string BaseDirectory;
        public string Version = "2.0";
        public string Generator = "";
        public string Copyright = "";
        public int DefaultScene = 0;
        public List<string> Warnings = new List<string>();

        public List<byte[]> Buffers = new List<byte[]>();
        public List<GltfBufferView> BufferViews = new List<GltfBufferView>();
        public List<GltfAccessor> Accessors = new List<GltfAccessor>();
        public List<GltfImage> Images = new List<GltfImage>();
        public List<GltfSampler> Samplers = new List<GltfSampler>();
        public List<GltfTexture> Textures = new List<GltfTexture>();
        public List<GltfMaterial> Materials = new List<GltfMaterial>();
        public List<GltfMesh> Meshes = new List<GltfMesh>();
        public List<GltfSkin> Skins = new List<GltfSkin>();
        public List<GltfCamera> Cameras = new List<GltfCamera>();
        public List<GltfLight> Lights = new List<GltfLight>();
        public List<GltfNode> Nodes = new List<GltfNode>();
        public List<GltfScene> Scenes = new List<GltfScene>();
        public List<GltfAnimation> Animations = new List<GltfAnimation>();

        public bool HasDracoMeshes
        {
            get
            {
                foreach (var m in Meshes)
                    foreach (var p in m.Primitives)
                        if (p.HasDraco) return true;
                return false;
            }
        }

        public static GltfDocument Load(string path, bool metadataOnly = false)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("glTF/GLB file not found.", path);

            var doc = new GltfDocument
            {
                FilePath = path,
                BaseDirectory = Path.GetDirectoryName(path) ?? ""
            };

            string jsonText;
            byte[] glbBinChunk = null;

            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length >= 12)
                {
                    uint magic = br.ReadUInt32();
                    if (magic == 0x46546C67) // "glTF"
                    {
                        uint version = br.ReadUInt32();
                        if (version != 2)
                            throw new NotSupportedException($"Unsupported GLB version: {version}. Only glTF 2.0 is supported.");
                        uint totalLength = br.ReadUInt32();

                        string jsonChunkStr = null;
                        while (fs.Position + 8 <= fs.Length && fs.Position < totalLength)
                        {
                            uint chunkLength = br.ReadUInt32();
                            uint chunkType = br.ReadUInt32();
                            if (chunkType == 0x4E4F534A) // JSON
                            {
                                byte[] jsonBytes = br.ReadBytes((int)chunkLength);
                                jsonChunkStr = Encoding.UTF8.GetString(jsonBytes);
                            }
                            else if (chunkType == 0x004E4942) // BIN
                            {
                                if (metadataOnly)
                                {
                                    fs.Seek(chunkLength, SeekOrigin.Current);
                                }
                                else
                                {
                                    glbBinChunk = br.ReadBytes((int)chunkLength);
                                }
                            }
                            else
                            {
                                fs.Seek(chunkLength, SeekOrigin.Current);
                            }
                        }

                        if (jsonChunkStr == null)
                            throw new InvalidDataException("GLB file does not contain a JSON chunk.");
                        jsonText = jsonChunkStr;
                    }
                    else
                    {
                        fs.Position = 0;
                        using (var sr = new StreamReader(fs, Encoding.UTF8, true, 65536, true))
                            jsonText = sr.ReadToEnd();
                    }
                }
                else
                {
                    fs.Position = 0;
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true, 65536, true))
                        jsonText = sr.ReadToEnd();
                }
            }

            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
            var root = serializer.Deserialize<Dictionary<string, object>>(jsonText);
            if (root == null)
                throw new InvalidDataException("Failed to parse glTF JSON.");

            doc.ParseRoot(root, glbBinChunk, metadataOnly);
            return doc;
        }

        private void ParseRoot(Dictionary<string, object> root, byte[] glbBinChunk, bool metadataOnly)
        {
            if (TryGetDict(root, "asset", out var asset))
            {
                Version = GetString(asset, "version", "2.0");
                Generator = GetString(asset, "generator", "");
                Copyright = GetString(asset, "copyright", "");
            }

            DefaultScene = GetInt(root, "scene", 0);

            if (!metadataOnly)
            {
                // Buffers
                if (TryGetList(root, "buffers", out var bufList))
                {
                    for (int i = 0; i < bufList.Count; i++)
                    {
                        var bDict = bufList[i] as Dictionary<string, object>;
                        if (bDict == null) { Buffers.Add(new byte[0]); continue; }
                        string uri = GetString(bDict, "uri", null);
                        if (string.IsNullOrEmpty(uri))
                        {
                            Buffers.Add(glbBinChunk ?? new byte[0]);
                        }
                        else if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        {
                            Buffers.Add(DecodeDataUri(uri));
                        }
                        else
                        {
                            string fullPath = Path.Combine(BaseDirectory, Uri.UnescapeDataString(uri));
                            if (File.Exists(fullPath))
                                Buffers.Add(File.ReadAllBytes(fullPath));
                            else
                            {
                                Warnings.Add($"Missing external buffer: {uri}");
                                Buffers.Add(new byte[0]);
                            }
                        }
                    }
                }

                // BufferViews
                if (TryGetList(root, "bufferViews", out var bvList))
                {
                    foreach (Dictionary<string, object> bv in bvList)
                    {
                        BufferViews.Add(new GltfBufferView
                        {
                            Buffer = GetInt(bv, "buffer", 0),
                            ByteOffset = GetInt(bv, "byteOffset", 0),
                            ByteLength = GetInt(bv, "byteLength", 0),
                            ByteStride = GetInt(bv, "byteStride", 0)
                        });
                    }
                }

                // Accessors
                if (TryGetList(root, "accessors", out var accList))
                {
                    foreach (Dictionary<string, object> acc in accList)
                    {
                        var a = new GltfAccessor
                        {
                            BufferView = GetInt(acc, "bufferView", -1),
                            ByteOffset = GetInt(acc, "byteOffset", 0),
                            ComponentType = GetInt(acc, "componentType", 5126),
                            Normalized = GetBool(acc, "normalized", false),
                            Count = GetInt(acc, "count", 0),
                            Type = GetString(acc, "type", "SCALAR")
                        };
                        if (TryGetDict(acc, "sparse", out var sp))
                        {
                            var sparse = new GltfSparse { Count = GetInt(sp, "count", 0) };
                            if (TryGetDict(sp, "indices", out var spi))
                            {
                                sparse.Indices = new GltfSparseIndices
                                {
                                    BufferView = GetInt(spi, "bufferView", -1),
                                    ByteOffset = GetInt(spi, "byteOffset", 0),
                                    ComponentType = GetInt(spi, "componentType", 5123)
                                };
                            }
                            if (TryGetDict(sp, "values", out var spv))
                            {
                                sparse.Values = new GltfSparseValues
                                {
                                    BufferView = GetInt(spv, "bufferView", -1),
                                    ByteOffset = GetInt(spv, "byteOffset", 0)
                                };
                            }
                            a.Sparse = sparse;
                        }
                        Accessors.Add(a);
                    }
                }
            }

            // Images
            if (TryGetList(root, "images", out var imgList))
            {
                foreach (Dictionary<string, object> img in imgList)
                {
                    Images.Add(new GltfImage
                    {
                        Name = GetString(img, "name", null),
                        Uri = GetString(img, "uri", null),
                        MimeType = GetString(img, "mimeType", null),
                        BufferView = GetInt(img, "bufferView", -1)
                    });
                }
            }

            // Samplers
            if (TryGetList(root, "samplers", out var smpList))
            {
                foreach (Dictionary<string, object> smp in smpList)
                {
                    Samplers.Add(new GltfSampler
                    {
                        MagFilter = GetInt(smp, "magFilter", 9729),
                        MinFilter = GetInt(smp, "minFilter", 9987),
                        WrapS = GetInt(smp, "wrapS", 10497),
                        WrapT = GetInt(smp, "wrapT", 10497)
                    });
                }
            }

            // Textures
            if (TryGetList(root, "textures", out var texList))
            {
                foreach (Dictionary<string, object> tex in texList)
                {
                    int src = GetInt(tex, "source", -1);
                    if (src < 0 && TryGetDict(tex, "extensions", out var texExt))
                    {
                        if (TryGetDict(texExt, "EXT_texture_webp", out var webp))
                            src = GetInt(webp, "source", -1);
                        else if (TryGetDict(texExt, "KHR_texture_basisu", out var basisu))
                            src = GetInt(basisu, "source", -1);
                    }
                    Textures.Add(new GltfTexture
                    {
                        Name = GetString(tex, "name", null),
                        Sampler = GetInt(tex, "sampler", -1),
                        Source = src
                    });
                }
            }

            // Materials
            if (TryGetList(root, "materials", out var matList))
            {
                foreach (Dictionary<string, object> mat in matList)
                    Materials.Add(ParseMaterial(mat));
            }

            // Meshes
            if (TryGetList(root, "meshes", out var meshList))
            {
                foreach (Dictionary<string, object> m in meshList)
                {
                    var mesh = new GltfMesh
                    {
                        Name = GetString(m, "name", null),
                        Weights = GetFloatArray(m, "weights")
                    };
                    if (TryGetDict(m, "extras", out var ex)) mesh.Extras = ex;

                    if (TryGetList(m, "primitives", out var primList))
                    {
                        foreach (Dictionary<string, object> p in primList)
                        {
                            var prim = new GltfPrimitive
                            {
                                Indices = GetInt(p, "indices", -1),
                                Material = GetInt(p, "material", -1),
                                Mode = GetInt(p, "mode", 4)
                            };
                            if (TryGetDict(p, "attributes", out var attrs))
                            {
                                foreach (var kv in attrs)
                                    prim.Attributes[kv.Key] = Convert.ToInt32(kv.Value);
                            }
                            if (TryGetList(p, "targets", out var targets))
                            {
                                foreach (Dictionary<string, object> t in targets)
                                {
                                    var tDict = new Dictionary<string, int>();
                                    foreach (var kv in t)
                                        tDict[kv.Key] = Convert.ToInt32(kv.Value);
                                    prim.Targets.Add(tDict);
                                }
                            }
                            if (TryGetDict(p, "extensions", out var pExt) && pExt.ContainsKey("KHR_draco_mesh_compression"))
                            {
                                prim.HasDraco = true;
                            }
                            mesh.Primitives.Add(prim);
                        }
                    }
                    Meshes.Add(mesh);
                }
            }

            // Skins
            if (TryGetList(root, "skins", out var skinList))
            {
                foreach (Dictionary<string, object> s in skinList)
                {
                    var skin = new GltfSkin
                    {
                        Name = GetString(s, "name", null),
                        InverseBindMatrices = GetInt(s, "inverseBindMatrices", -1),
                        Skeleton = GetInt(s, "skeleton", -1),
                        Joints = GetIntList(s, "joints")
                    };
                    Skins.Add(skin);
                }
            }

            // Cameras
            if (TryGetList(root, "cameras", out var camList))
            {
                foreach (Dictionary<string, object> c in camList)
                {
                    var cam = new GltfCamera
                    {
                        Name = GetString(c, "name", null),
                        Type = GetString(c, "type", "perspective")
                    };
                    if (TryGetDict(c, "perspective", out var persp))
                    {
                        cam.YFov = GetFloat(persp, "yfov", 0.785398f);
                        cam.AspectRatio = GetFloat(persp, "aspectRatio", 0f);
                        cam.ZNear = GetFloat(persp, "znear", 0.1f);
                        cam.ZFar = GetFloat(persp, "zfar", 1000f);
                    }
                    if (TryGetDict(c, "orthographic", out var ortho))
                    {
                        cam.XMag = GetFloat(ortho, "xmag", 1f);
                        cam.YMag = GetFloat(ortho, "ymag", 1f);
                        cam.ZNear = GetFloat(ortho, "znear", 0.1f);
                        cam.ZFar = GetFloat(ortho, "zfar", 1000f);
                    }
                    Cameras.Add(cam);
                }
            }

            // KHR_lights_punctual
            if (TryGetDict(root, "extensions", out var rootExt) &&
                TryGetDict(rootExt, "KHR_lights_punctual", out var khrLights) &&
                TryGetList(khrLights, "lights", out var lightList))
            {
                foreach (Dictionary<string, object> l in lightList)
                {
                    var light = new GltfLight
                    {
                        Name = GetString(l, "name", null),
                        Type = GetString(l, "type", "point"),
                        Color = GetFloatArray(l, "color") ?? new float[] { 1f, 1f, 1f },
                        Intensity = GetFloat(l, "intensity", 1f),
                        Range = GetFloat(l, "range", 0f)
                    };
                    if (TryGetDict(l, "spot", out var spot))
                    {
                        light.InnerConeAngle = GetFloat(spot, "innerConeAngle", 0f);
                        light.OuterConeAngle = GetFloat(spot, "outerConeAngle", 0.785398f);
                    }
                    Lights.Add(light);
                }
            }

            // Nodes
            if (TryGetList(root, "nodes", out var nodeList))
            {
                foreach (Dictionary<string, object> n in nodeList)
                {
                    var node = new GltfNode
                    {
                        Name = GetString(n, "name", null),
                        Children = GetIntList(n, "children"),
                        Mesh = GetInt(n, "mesh", -1),
                        Skin = GetInt(n, "skin", -1),
                        Camera = GetInt(n, "camera", -1),
                        Matrix = GetFloatArray(n, "matrix"),
                        Translation = GetFloatArray(n, "translation"),
                        Rotation = GetFloatArray(n, "rotation"),
                        Scale = GetFloatArray(n, "scale"),
                        Weights = GetFloatArray(n, "weights")
                    };
                    if (TryGetDict(n, "extras", out var ex)) node.Extras = ex;
                    if (TryGetDict(n, "extensions", out var nExt))
                    {
                        if (TryGetDict(nExt, "KHR_lights_punctual", out var nl))
                            node.Light = GetInt(nl, "light", -1);
                        if (TryGetDict(nExt, "EXT_mesh_gpu_instancing", out var gpuInst) &&
                            TryGetDict(gpuInst, "attributes", out var gpuAttrs))
                        {
                            node.GpuInstanceAttributes = new Dictionary<string, int>();
                            foreach (var kv in gpuAttrs)
                                node.GpuInstanceAttributes[kv.Key] = Convert.ToInt32(kv.Value);
                        }
                    }
                    Nodes.Add(node);
                }
            }

            // Scenes
            if (TryGetList(root, "scenes", out var sceneList))
            {
                foreach (Dictionary<string, object> sc in sceneList)
                {
                    Scenes.Add(new GltfScene
                    {
                        Name = GetString(sc, "name", null),
                        Nodes = GetIntList(sc, "nodes")
                    });
                }
            }

            // Animations
            if (TryGetList(root, "animations", out var animList))
            {
                foreach (Dictionary<string, object> a in animList)
                {
                    var anim = new GltfAnimation { Name = GetString(a, "name", null) };
                    if (TryGetList(a, "samplers", out var sampList))
                    {
                        foreach (Dictionary<string, object> s in sampList)
                        {
                            anim.Samplers.Add(new GltfAnimationSampler
                            {
                                Input = GetInt(s, "input", -1),
                                Output = GetInt(s, "output", -1),
                                Interpolation = GetString(s, "interpolation", "LINEAR")
                            });
                        }
                    }
                    if (TryGetList(a, "channels", out var chanList))
                    {
                        foreach (Dictionary<string, object> ch in chanList)
                        {
                            var chan = new GltfAnimationChannel { Sampler = GetInt(ch, "sampler", -1) };
                            if (TryGetDict(ch, "target", out var tgt))
                            {
                                chan.TargetNode = GetInt(tgt, "node", -1);
                                chan.TargetPath = GetString(tgt, "path", null);
                            }
                            anim.Channels.Add(chan);
                        }
                    }
                    Animations.Add(anim);
                }
            }
        }

        private GltfMaterial ParseMaterial(Dictionary<string, object> mat)
        {
            var m = new GltfMaterial
            {
                Name = GetString(mat, "name", null),
                EmissiveFactor = GetFloatArray(mat, "emissiveFactor") ?? new float[] { 0f, 0f, 0f },
                AlphaMode = GetString(mat, "alphaMode", "OPAQUE"),
                AlphaCutoff = GetFloat(mat, "alphaCutoff", 0.5f),
                DoubleSided = GetBool(mat, "doubleSided", false)
            };

            if (TryGetDict(mat, "pbrMetallicRoughness", out var pbr))
            {
                m.BaseColorFactor = GetFloatArray(pbr, "baseColorFactor") ?? new float[] { 1f, 1f, 1f, 1f };
                m.BaseColorTexture = ParseTextureInfo(pbr, "baseColorTexture");
                m.MetallicFactor = GetFloat(pbr, "metallicFactor", 1f);
                m.RoughnessFactor = GetFloat(pbr, "roughnessFactor", 1f);
                m.MetallicRoughnessTexture = ParseTextureInfo(pbr, "metallicRoughnessTexture");
            }

            m.NormalTexture = ParseTextureInfo(mat, "normalTexture");
            m.OcclusionTexture = ParseTextureInfo(mat, "occlusionTexture");
            m.EmissiveTexture = ParseTextureInfo(mat, "emissiveTexture");

            if (TryGetDict(mat, "extensions", out var ext))
            {
                if (ext.ContainsKey("KHR_materials_unlit"))
                    m.IsUnlit = true;

                if (TryGetDict(ext, "KHR_materials_ior", out var ior))
                    m.Ior = GetFloat(ior, "ior", 1.5f);

                if (TryGetDict(ext, "KHR_materials_emissive_strength", out var emStr))
                    m.EmissiveStrength = GetFloat(emStr, "emissiveStrength", 1.0f);

                if (TryGetDict(ext, "KHR_materials_transmission", out var trans))
                {
                    m.TransmissionFactor = GetFloat(trans, "transmissionFactor", 0f);
                    m.TransmissionTexture = ParseTextureInfo(trans, "transmissionTexture");
                }

                if (TryGetDict(ext, "KHR_materials_clearcoat", out var cc))
                {
                    m.ClearcoatFactor = GetFloat(cc, "clearcoatFactor", 0f);
                    m.ClearcoatRoughnessFactor = GetFloat(cc, "clearcoatRoughnessFactor", 0f);
                    m.ClearcoatTexture = ParseTextureInfo(cc, "clearcoatTexture");
                    m.ClearcoatRoughnessTexture = ParseTextureInfo(cc, "clearcoatRoughnessTexture");
                    m.ClearcoatNormalTexture = ParseTextureInfo(cc, "clearcoatNormalTexture");
                }

                if (TryGetDict(ext, "KHR_materials_sheen", out var sheen))
                {
                    m.SheenColorFactor = GetFloatArray(sheen, "sheenColorFactor") ?? new float[] { 0f, 0f, 0f };
                    m.SheenRoughnessFactor = GetFloat(sheen, "sheenRoughnessFactor", 0f);
                }

                if (TryGetDict(ext, "KHR_materials_specular", out var spec))
                {
                    m.SpecularFactor = GetFloat(spec, "specularFactor", 1f);
                    m.SpecularColorFactor = GetFloatArray(spec, "specularColorFactor") ?? new float[] { 1f, 1f, 1f };
                }

                if (TryGetDict(ext, "KHR_materials_anisotropy", out var aniso))
                {
                    m.AnisotropyStrength = GetFloat(aniso, "anisotropyStrength", 0f);
                    m.AnisotropyRotation = GetFloat(aniso, "anisotropyRotation", 0f);
                }

                if (TryGetDict(ext, "KHR_materials_iridescence", out var irid))
                {
                    m.IridescenceFactor = GetFloat(irid, "iridescenceFactor", 0f);
                }
            }

            return m;
        }

        private GltfTextureInfo ParseTextureInfo(Dictionary<string, object> parent, string key)
        {
            if (!TryGetDict(parent, key, out var td)) return null;
            var info = new GltfTextureInfo
            {
                Index = GetInt(td, "index", -1),
                TexCoord = GetInt(td, "texCoord", 0),
                Scale = GetFloat(td, "scale", 1f),
                Strength = GetFloat(td, "strength", 1f)
            };
            if (TryGetDict(td, "extensions", out var ext) &&
                TryGetDict(ext, "KHR_texture_transform", out var tt))
            {
                info.Transform = new GltfTextureTransform
                {
                    Offset = GetFloatArray(tt, "offset") ?? new float[] { 0f, 0f },
                    Rotation = GetFloat(tt, "rotation", 0f),
                    Scale = GetFloatArray(tt, "scale") ?? new float[] { 1f, 1f }
                };
                if (tt.ContainsKey("texCoord"))
                    info.Transform.TexCoord = GetInt(tt, "texCoord", 0);
            }
            return info;
        }

        public byte[] GetImageBytes(int imageIndex, out string ext)
        {
            ext = ".png";
            if (imageIndex < 0 || imageIndex >= Images.Count) return null;
            var img = Images[imageIndex];

            if (!string.IsNullOrEmpty(img.MimeType))
            {
                if (img.MimeType.Contains("jpeg") || img.MimeType.Contains("jpg")) ext = ".jpg";
                else if (img.MimeType.Contains("webp")) ext = ".webp";
                else if (img.MimeType.Contains("ktx")) ext = ".ktx2";
                else if (img.MimeType.Contains("bmp")) ext = ".bmp";
                else if (img.MimeType.Contains("png")) ext = ".png";
            }
            else if (!string.IsNullOrEmpty(img.Uri) && !img.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                string uExt = Path.GetExtension(img.Uri);
                if (!string.IsNullOrEmpty(uExt)) ext = uExt.ToLowerInvariant();
            }

            if (img.DecodedBytes != null) return img.DecodedBytes;

            byte[] rawBytes = null;
            if (img.BufferView >= 0 && img.BufferView < BufferViews.Count)
            {
                var bv = BufferViews[img.BufferView];
                byte[] buf = Buffers[bv.Buffer];
                rawBytes = new byte[bv.ByteLength];
                Array.Copy(buf, bv.ByteOffset, rawBytes, 0, bv.ByteLength);
            }
            else if (!string.IsNullOrEmpty(img.Uri))
            {
                if (img.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    rawBytes = DecodeDataUri(img.Uri);
                }
                else
                {
                    string fullPath = Path.Combine(BaseDirectory, Uri.UnescapeDataString(img.Uri));
                    if (File.Exists(fullPath))
                        rawBytes = File.ReadAllBytes(fullPath);
                }
            }

            if (rawBytes == null || rawBytes.Length == 0) return null;

            // Detect actual format from magic bytes
            if (rawBytes.Length >= 12 && rawBytes[0] == 0x52 && rawBytes[1] == 0x49 && rawBytes[2] == 0x46 && rawBytes[3] == 0x46 &&
                rawBytes[8] == 0x57 && rawBytes[9] == 0x45 && rawBytes[10] == 0x42 && rawBytes[11] == 0x50)
            {
                ext = ".webp";
                if (TryConvertToPngViaWic(rawBytes, out byte[] pngBytes))
                {
                    rawBytes = pngBytes;
                    ext = ".png";
                }
            }
            else if (rawBytes.Length >= 8 && rawBytes[0] == 0x89 && rawBytes[1] == 0x50 && rawBytes[2] == 0x4E && rawBytes[3] == 0x47)
            {
                ext = ".png";
            }
            else if (rawBytes.Length >= 3 && rawBytes[0] == 0xFF && rawBytes[1] == 0xD8 && rawBytes[2] == 0xFF)
            {
                ext = ".jpg";
            }
            else if (rawBytes.Length >= 2 && rawBytes[0] == 0x42 && rawBytes[1] == 0x4D)
            {
                ext = ".bmp";
            }

            img.DecodedBytes = rawBytes;
            return rawBytes;
        }

        private static bool TryConvertToPngViaWic(byte[] srcBytes, out byte[] pngBytes)
        {
            pngBytes = null;
            try
            {
                using (var inStream = new MemoryStream(srcBytes))
                {
                    var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                        inStream,
                        System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    if (decoder.Frames.Count == 0) return false;
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(decoder.Frames[0]);
                    using (var outStream = new MemoryStream())
                    {
                        encoder.Save(outStream);
                        pngBytes = outStream.ToArray();
                        return pngBytes.Length > 0;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        #region Accessor Readers

        public static int ComponentByteSize(int componentType)
        {
            switch (componentType)
            {
                case 5120: // BYTE
                case 5121: // UNSIGNED_BYTE
                    return 1;
                case 5122: // SHORT
                case 5123: // UNSIGNED_SHORT
                    return 2;
                case 5125: // UNSIGNED_INT
                case 5126: // FLOAT
                    return 4;
                default:
                    return 4;
            }
        }

        public static int ComponentCount(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                case "MAT2": return 4;
                case "MAT3": return 9;
                case "MAT4": return 16;
                default: return 1;
            }
        }

        private float ReadComponentAsFloat(byte[] buf, int offset, int componentType, bool normalized)
        {
            switch (componentType)
            {
                case 5126: // FLOAT
                    return BitConverter.ToSingle(buf, offset);
                case 5120: // BYTE
                {
                    sbyte v = (sbyte)buf[offset];
                    return normalized ? Math.Max(v / 127f, -1f) : v;
                }
                case 5121: // UNSIGNED_BYTE
                {
                    byte v = buf[offset];
                    return normalized ? v / 255f : v;
                }
                case 5122: // SHORT
                {
                    short v = BitConverter.ToInt16(buf, offset);
                    return normalized ? Math.Max(v / 32767f, -1f) : v;
                }
                case 5123: // UNSIGNED_SHORT
                {
                    ushort v = BitConverter.ToUInt16(buf, offset);
                    return normalized ? v / 65535f : v;
                }
                case 5125: // UNSIGNED_INT
                {
                    uint v = BitConverter.ToUInt32(buf, offset);
                    return normalized ? v / 4294967295f : v;
                }
                default:
                    return 0f;
            }
        }

        private int ReadComponentAsInt(byte[] buf, int offset, int componentType)
        {
            switch (componentType)
            {
                case 5120: return (sbyte)buf[offset];
                case 5121: return buf[offset];
                case 5122: return BitConverter.ToInt16(buf, offset);
                case 5123: return BitConverter.ToUInt16(buf, offset);
                case 5125: return (int)BitConverter.ToUInt32(buf, offset);
                case 5126: return (int)BitConverter.ToSingle(buf, offset);
                default: return 0;
            }
        }

        public float[] ReadRawFloats(int accessorIndex, out int compCount)
        {
            compCount = 1;
            if (accessorIndex < 0 || accessorIndex >= Accessors.Count) return new float[0];
            var acc = Accessors[accessorIndex];
            compCount = ComponentCount(acc.Type);
            int compSize = ComponentByteSize(acc.ComponentType);
            float[] result = new float[acc.Count * compCount];

            if (acc.BufferView >= 0 && acc.BufferView < BufferViews.Count)
            {
                var bv = BufferViews[acc.BufferView];
                byte[] buf = Buffers[bv.Buffer];
                int stride = bv.ByteStride > 0 ? bv.ByteStride : compCount * compSize;
                int baseOff = bv.ByteOffset + acc.ByteOffset;

                for (int i = 0; i < acc.Count; i++)
                {
                    int elemOff = baseOff + i * stride;
                    for (int c = 0; c < compCount; c++)
                    {
                        result[i * compCount + c] = ReadComponentAsFloat(buf, elemOff + c * compSize, acc.ComponentType, acc.Normalized);
                    }
                }
            }

            // Apply sparse override if present
            if (acc.Sparse != null && acc.Sparse.Count > 0 && acc.Sparse.Indices != null && acc.Sparse.Values != null)
            {
                var idxBv = BufferViews[acc.Sparse.Indices.BufferView];
                byte[] idxBuf = Buffers[idxBv.Buffer];
                int idxOff = idxBv.ByteOffset + acc.Sparse.Indices.ByteOffset;
                int idxCompSize = ComponentByteSize(acc.Sparse.Indices.ComponentType);

                var valBv = BufferViews[acc.Sparse.Values.BufferView];
                byte[] valBuf = Buffers[valBv.Buffer];
                int valOff = valBv.ByteOffset + acc.Sparse.Values.ByteOffset;
                int valStride = valBv.ByteStride > 0 ? valBv.ByteStride : compCount * compSize;

                for (int i = 0; i < acc.Sparse.Count; i++)
                {
                    int targetIdx = ReadComponentAsInt(idxBuf, idxOff + i * idxCompSize, acc.Sparse.Indices.ComponentType);
                    if (targetIdx >= 0 && targetIdx < acc.Count)
                    {
                        int vOff = valOff + i * valStride;
                        for (int c = 0; c < compCount; c++)
                        {
                            result[targetIdx * compCount + c] = ReadComponentAsFloat(valBuf, vOff + c * compSize, acc.ComponentType, acc.Normalized);
                        }
                    }
                }
            }

            return result;
        }

        public int[] ReadScalarInt(int accessorIndex)
        {
            if (accessorIndex < 0 || accessorIndex >= Accessors.Count) return new int[0];
            var acc = Accessors[accessorIndex];
            int[] result = new int[acc.Count];
            if (acc.BufferView >= 0 && acc.BufferView < BufferViews.Count)
            {
                var bv = BufferViews[acc.BufferView];
                byte[] buf = Buffers[bv.Buffer];
                int compSize = ComponentByteSize(acc.ComponentType);
                int stride = bv.ByteStride > 0 ? bv.ByteStride : compSize;
                int baseOff = bv.ByteOffset + acc.ByteOffset;
                for (int i = 0; i < acc.Count; i++)
                    result[i] = ReadComponentAsInt(buf, baseOff + i * stride, acc.ComponentType);
            }
            return result;
        }

        public int[] ReadJointIndices(int accessorIndex, out int compCount)
        {
            compCount = 4;
            if (accessorIndex < 0 || accessorIndex >= Accessors.Count) return new int[0];
            var acc = Accessors[accessorIndex];
            compCount = ComponentCount(acc.Type);
            int[] result = new int[acc.Count * compCount];
            if (acc.BufferView >= 0 && acc.BufferView < BufferViews.Count)
            {
                var bv = BufferViews[acc.BufferView];
                byte[] buf = Buffers[bv.Buffer];
                int compSize = ComponentByteSize(acc.ComponentType);
                int stride = bv.ByteStride > 0 ? bv.ByteStride : compCount * compSize;
                int baseOff = bv.ByteOffset + acc.ByteOffset;
                for (int i = 0; i < acc.Count; i++)
                {
                    int elemOff = baseOff + i * stride;
                    for (int c = 0; c < compCount; c++)
                        result[i * compCount + c] = ReadComponentAsInt(buf, elemOff + c * compSize, acc.ComponentType);
                }
            }
            return result;
        }

        public float[] ReadScalarFloat(int accessorIndex)
        {
            var data = ReadRawFloats(accessorIndex, out _);
            return data;
        }

        public Vec2[] ReadVec2(int accessorIndex)
        {
            var data = ReadRawFloats(accessorIndex, out int cc);
            int count = data.Length / cc;
            var res = new Vec2[count];
            for (int i = 0; i < count; i++)
                res[i] = new Vec2(data[i * cc], cc > 1 ? data[i * cc + 1] : 0f);
            return res;
        }

        public Vec3[] ReadVec3(int accessorIndex)
        {
            var data = ReadRawFloats(accessorIndex, out int cc);
            int count = data.Length / cc;
            var res = new Vec3[count];
            for (int i = 0; i < count; i++)
                res[i] = new Vec3(data[i * cc], cc > 1 ? data[i * cc + 1] : 0f, cc > 2 ? data[i * cc + 2] : 0f);
            return res;
        }

        public Vec4[] ReadVec4(int accessorIndex, float defaultW = 1f)
        {
            var data = ReadRawFloats(accessorIndex, out int cc);
            int count = data.Length / cc;
            var res = new Vec4[count];
            for (int i = 0; i < count; i++)
                res[i] = new Vec4(
                    data[i * cc],
                    cc > 1 ? data[i * cc + 1] : 0f,
                    cc > 2 ? data[i * cc + 2] : 0f,
                    cc > 3 ? data[i * cc + 3] : defaultW);
            return res;
        }

        public Mat4[] ReadMat4(int accessorIndex)
        {
            var data = ReadRawFloats(accessorIndex, out int cc);
            int count = data.Length / 16;
            var res = new Mat4[count];
            for (int i = 0; i < count; i++)
            {
                var m = new float[16];
                Array.Copy(data, i * 16, m, 0, 16);
                res[i] = new Mat4 { M = m };
            }
            return res;
        }

        #endregion

        #region JSON Helpers

        private static byte[] DecodeDataUri(string uri)
        {
            int comma = uri.IndexOf(',');
            if (comma < 0) return new byte[0];
            string b64 = uri.Substring(comma + 1);
            return Convert.FromBase64String(b64);
        }

        private static bool TryGetDict(Dictionary<string, object> d, string key, out Dictionary<string, object> val)
        {
            val = null;
            if (d != null && d.TryGetValue(key, out object obj) && obj is Dictionary<string, object> dict)
            {
                val = dict;
                return true;
            }
            return false;
        }

        private static bool TryGetList(Dictionary<string, object> d, string key, out ArrayList val)
        {
            val = null;
            if (d != null && d.TryGetValue(key, out object obj) && obj is ArrayList list)
            {
                val = list;
                return true;
            }
            return false;
        }

        private static string GetString(Dictionary<string, object> d, string key, string def)
        {
            if (d != null && d.TryGetValue(key, out object obj) && obj != null)
                return obj.ToString();
            return def;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            if (d != null && d.TryGetValue(key, out object obj) && obj != null)
                return Convert.ToInt32(obj, CultureInfo.InvariantCulture);
            return def;
        }

        private static float GetFloat(Dictionary<string, object> d, string key, float def)
        {
            if (d != null && d.TryGetValue(key, out object obj) && obj != null)
                return Convert.ToSingle(obj, CultureInfo.InvariantCulture);
            return def;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            if (d != null && d.TryGetValue(key, out object obj) && obj != null)
                return Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            return def;
        }

        private static float[] GetFloatArray(Dictionary<string, object> d, string key)
        {
            if (!TryGetList(d, key, out var list)) return null;
            var res = new float[list.Count];
            for (int i = 0; i < list.Count; i++)
                res[i] = Convert.ToSingle(list[i], CultureInfo.InvariantCulture);
            return res;
        }

        private static List<int> GetIntList(Dictionary<string, object> d, string key)
        {
            var res = new List<int>();
            if (!TryGetList(d, key, out var list)) return res;
            foreach (var item in list)
                res.Add(Convert.ToInt32(item, CultureInfo.InvariantCulture));
            return res;
        }

        #endregion
    }
}
