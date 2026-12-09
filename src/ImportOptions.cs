using System;
using System.IO;
using System.Web.Script.Serialization;

namespace JK_glTF_Importer
{
    public enum MaterialTargetType
    {
        Auto = 0,          // glTF Material if available in 3ds Max, else Physical Material
        Physical = 1,      // Autodesk Physical Material
        GltfMaterial = 2,  // 3ds Max 2023+ glTFMaterial
        Standard = 3,      // Legacy Standard Material
        Corona = 4         // Chaos Corona (CoronaPhysicalMtl / CoronaMtl)
    }

    public enum UnitScaleMode
    {
        AutoFromSystemUnits = 0,
        Manual = 1
    }

    public enum TextureExtractMode
    {
        SubfolderBesideFile = 0,
        TempFolder = 1,
        CustomFolder = 2
    }

    public enum BoneStyleMode
    {
        BlenderLike = 0,
        DummyHelpers = 1
    }

    public class ImportOptions
    {
        // Geometry & Transform
        public bool ImportMeshes { get; set; } = true;
        public bool ImportNormals { get; set; } = true;
        public bool ImportTangents { get; set; } = true;
        public bool ImportAllUVs { get; set; } = true;
        public bool ImportVertexColors { get; set; } = true;
        public bool WeldVertices { get; set; } = false;
        public bool AutoSmooth { get; set; } = true;
        public float AutoSmoothAngle { get; set; } = 45.0f;
        public bool InstanceSharedMeshes { get; set; } = true;
        public bool ImportGpuInstancing { get; set; } = true;

        public bool ConvertYUpToZUp { get; set; } = true;
        public UnitScaleMode ScaleMode { get; set; } = UnitScaleMode.AutoFromSystemUnits;
        public float ManualScaleFactor { get; set; } = 1.0f;

        // Materials & Textures
        public bool ImportMaterials { get; set; } = true;
        public MaterialTargetType MaterialType { get; set; } = MaterialTargetType.Auto;
        public bool ExtractEmbeddedTextures { get; set; } = true;
        public TextureExtractMode TextureMode { get; set; } = TextureExtractMode.SubfolderBesideFile;
        public string CustomTextureFolder { get; set; } = "";
        public bool ApplyTextureTransform { get; set; } = true;
        public bool RespectDoubleSided { get; set; } = true;

        // Rigging & Animation
        public bool ImportSkins { get; set; } = true;
        public BoneStyleMode BoneStyle { get; set; } = BoneStyleMode.BlenderLike;
        public float BoneDisplaySize { get; set; } = 0.05f; // meters (scaled by unit scale)
        public bool ImportMorphTargets { get; set; } = true;

        public bool ImportAnimations { get; set; } = true;
        public int SelectedAnimationIndex { get; set; } = -1; // -1 = All Clips (merged/active)
        public int AnimationFps { get; set; } = 0; // 0 = Use 3ds Max Scene FPS
        public bool AdjustSceneTimeRange { get; set; } = true;

        // Scene Objects & Extras
        public bool ImportCameras { get; set; } = true;
        public bool ImportLights { get; set; } = true;
        public bool ImportExtrasAsUserProps { get; set; } = true;
        public bool GroupByScene { get; set; } = false;

        public static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JK_glTF_Importer",
            "settings.json");

        public static ImportOptions LoadSaved()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var ser = new JavaScriptSerializer();
                    var loaded = ser.Deserialize<ImportOptions>(json);
                    if (loaded != null) return loaded;
                }
            }
            catch { }
            return new ImportOptions();
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                var ser = new JavaScriptSerializer();
                File.WriteAllText(SettingsPath, ser.Serialize(this));
            }
            catch { }
        }

        public void ApplyPreset(string presetName)
        {
            switch (presetName)
            {
                case "Blender":
                    ConvertYUpToZUp = true;
                    ScaleMode = UnitScaleMode.AutoFromSystemUnits;
                    ImportMeshes = true;
                    ImportNormals = true;
                    ImportAllUVs = true;
                    ImportVertexColors = true;
                    WeldVertices = false;
                    InstanceSharedMeshes = true;
                    ImportMaterials = true;
                    MaterialType = MaterialTargetType.Auto;
                    ImportSkins = true;
                    BoneStyle = BoneStyleMode.BlenderLike;
                    ImportMorphTargets = true;
                    ImportAnimations = true;
                    ImportCameras = true;
                    ImportLights = true;
                    ImportExtrasAsUserProps = true;
                    break;

                case "StaticMesh":
                    ConvertYUpToZUp = true;
                    ScaleMode = UnitScaleMode.AutoFromSystemUnits;
                    ImportMeshes = true;
                    ImportNormals = true;
                    ImportAllUVs = true;
                    ImportVertexColors = true;
                    WeldVertices = true;
                    InstanceSharedMeshes = true;
                    ImportMaterials = true;
                    MaterialType = MaterialTargetType.Physical;
                    ImportSkins = false;
                    ImportMorphTargets = false;
                    ImportAnimations = false;
                    ImportCameras = false;
                    ImportLights = false;
                    break;

                case "Character":
                    ConvertYUpToZUp = true;
                    ScaleMode = UnitScaleMode.AutoFromSystemUnits;
                    ImportMeshes = true;
                    ImportNormals = true;
                    ImportAllUVs = true;
                    ImportVertexColors = true;
                    WeldVertices = false;
                    InstanceSharedMeshes = false;
                    ImportMaterials = true;
                    MaterialType = MaterialTargetType.Auto;
                    ImportSkins = true;
                    BoneStyle = BoneStyleMode.BlenderLike;
                    ImportMorphTargets = true;
                    ImportAnimations = true;
                    AdjustSceneTimeRange = true;
                    ImportCameras = false;
                    ImportLights = false;
                    break;
            }
        }
    }
}
